using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

public sealed class AgentPresenceFeed
{
    private readonly ConcurrentDictionary<Guid,Channel<byte[]>> clients=new();
    internal static readonly JsonSerializerOptions Json=new() {PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower};
    internal (ChannelReader<byte[]> Reader,Action Disconnect) Subscribe()
    {
        var id=Guid.NewGuid();
        var pipe=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128){SingleReader=true,FullMode=BoundedChannelFullMode.Wait});
        clients.TryAdd(id,pipe);
        return (pipe.Reader,()=>{clients.TryRemove(id,out _);pipe.Writer.TryComplete();});
    }
    internal void Publish(object message)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(message,Json);
        foreach(var (key,client) in clients)
        {
            if(client.Writer.TryWrite(bytes))continue;
            // A lagging subscriber reconnects to obtain a consistent replacement snapshot.
            clients.TryRemove(key,out _);
            client.Writer.TryComplete();
        }
    }
}

[Authorize, ApiController, Route("ws/agents")]
public sealed class AgentPresenceController(AppDbContext db,AgentPresenceFeed feed) : ControllerBase
{
    [HttpGet]
    public async Task Get(CancellationToken ct)
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest) {Response.StatusCode=400;return;}
        using var socket=await HttpContext.WebSockets.AcceptWebSocketAsync();
        var (reader,disconnect)=feed.Subscribe();
        try
        {
            var snapshot=await db.Agents.AsNoTracking().OrderByDescending(a=>a.CreatedAt).ToListAsync(ct);
            var initial=JsonSerializer.SerializeToUtf8Bytes(new {type="snapshot",agents=snapshot.Select(AgentRegistryController.Public)},AgentPresenceFeed.Json);
            await socket.SendAsync(initial,WebSocketMessageType.Text,true,ct);
            while (!ct.IsCancellationRequested && socket.State==WebSocketState.Open)
            {
                using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(TimeSpan.FromSeconds(30));
                byte[] next;
                try
                {
                    if (!await reader.WaitToReadAsync(wait.Token)) break;
                    if (!reader.TryRead(out var value)) continue;
                    next=value;
                }
                catch(OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    next="{\"type\":\"ping\"}"u8.ToArray();
                }
                await socket.SendAsync(next,WebSocketMessageType.Text,true,ct);
            }
        }
        catch (WebSocketException) { /* peer disconnected */ }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally {disconnect();}
    }
}
