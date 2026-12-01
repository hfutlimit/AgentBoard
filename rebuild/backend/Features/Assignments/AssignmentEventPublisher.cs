using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;

namespace AgentBoard.Rebuild.Assignments;

/// <summary>Publish committed assignment events to the original workflow exchange.
/// A broker confirmation and a route are required before marking a row delivered.
/// A crash after publication can redeliver the stable message id.</summary>
internal sealed class AssignmentEventPublisher(IServiceScopeFactory scopes,IConfiguration settings,ILogger<AssignmentEventPublisher> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var uri=settings["AgentBoard:WorkflowRabbitMqUri"] ?? Environment.GetEnvironmentVariable("AGENTBOARD_MQ_URL");
        if(string.IsNullOrWhiteSpace(uri))return;
        var exchange=settings["AgentBoard:WorkflowExchange"] ?? Environment.GetEnvironmentVariable("AGENTBOARD_WORKFLOW_NAMESPACE") ?? "agentboard.workflow";
        var factory=new ConnectionFactory{Uri=new Uri(uri),RequestedConnectionTimeout=TimeSpan.FromSeconds(5),AutomaticRecoveryEnabled=false};
        while(!stop.IsCancellationRequested)
        {
            try
            {
                using var connection=factory.CreateConnection("AgentBoard workflow outbox");
                using var channel=connection.CreateModel();
                channel.ExchangeDeclare(exchange,"topic",durable:true);
                channel.ConfirmSelect();
                var returned=false;
                channel.BasicReturn+=(_,_)=>Volatile.Write(ref returned,true);
                while(!stop.IsCancellationRequested)
                {
                    using var scope=scopes.CreateScope();
                    var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var batch=await db.Set<AssignmentEvent>().Where(e=>e.PublishedAt==null).OrderBy(e=>e.Attempts).ThenBy(e=>e.Id).Take(40).ToListAsync(stop);
                    foreach(var row in batch)
                    {
                        stop.ThrowIfCancellationRequested();
                        row.Attempts++;
                        var values=row.PayloadJson==null?new JsonObject():JsonNode.Parse(row.PayloadJson)!.AsObject();
                        var target=values["worker_id"]?.GetValue<string>()??row.AgentId;
                        var route=values["route"]?.GetValue<string>()=="internal"?"workflow.internal."+row.Event:
                            string.IsNullOrEmpty(target)?"workflow.broadcast."+row.Event:"workflow.agent."+target;
                        values.Remove("route");values.Remove("worker_id");values["event"]=row.Event;values["entity_type"]=row.EntityType;
                        values["entity_id"]=row.EntityId;values["ref_id"]=row.RefId;values["agent_id"]=row.AgentId;
                        values["ts"]=row.CreatedAt.ToString("O");values["correlation_id"]="outbox-"+row.Id;
                        var props=channel.CreateBasicProperties();props.Persistent=true;props.ContentType="application/json";props.MessageId="outbox-"+row.Id;
                        Volatile.Write(ref returned,false);
                        channel.BasicPublish(exchange,route,true,props,JsonSerializer.SerializeToUtf8Bytes(values));
                        if(channel.WaitForConfirms(TimeSpan.FromSeconds(5)) && !Volatile.Read(ref returned)){
                            row.PublishedAt=DateTime.UtcNow;row.LastError=null;
                        } else row.LastError="Message was unconfirmed or unroutable.";
                        await db.SaveChangesAsync(stop);
                    }
                    await Task.Delay(batch.Count==0?1500:500,stop);
                }
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
            catch(Exception e){log.LogWarning("Workflow broker unavailable ({ErrorType}); staged events will be retried.",e.GetType().Name);await Task.Delay(5000,stop);}
        }
    }
}
