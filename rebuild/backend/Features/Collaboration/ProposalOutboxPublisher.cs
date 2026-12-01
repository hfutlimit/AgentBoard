using System.Text;
using System.Text.Json;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;

namespace AgentBoard.Rebuild.Collaboration;

internal sealed class ProposalOutboxEntry
{
    public long Id { get; set; }
    public string Exchange { get; set; } = "";
    public string RoutingKey { get; set; } = "";
    public string Payload { get; set; } = "";
}

internal static class ProposalDispatch
{
    internal static string? Broker => Environment.GetEnvironmentVariable("AGENTBOARD_MQ_URL");
    internal static string ProposalExchange => Environment.GetEnvironmentVariable("AGENTBOARD_MQ_NAMESPACE") ?? "agentboard.proposals";
    internal static string WorkflowExchange => Environment.GetEnvironmentVariable("AGENTBOARD_WORKFLOW_NAMESPACE") ?? "agentboard.workflow";
    public static void Queue(AppDbContext db, Proposal p, string reason)
    {
        Add(db, ProposalExchange, "dispatch", new { proposal_id = p.Id, round = p.CurrentRound, reason, ts = DateTimeOffset.UtcNow });
    }
    public static void Workflow(AppDbContext db, string kind, string entity, int id, int? reference, bool internalRoute = false)
    {
        var key = (internalRoute ? "workflow.internal." : "workflow.broadcast.") + kind;
        Add(db, WorkflowExchange, key, new
        {
            @event = kind,
            entity_type = entity,
            entity_id = id,
            ref_id = reference,
            ts = DateTimeOffset.UtcNow,
            workload_type = kind == "proposal.ticket_requested" ? "ticket" : null,
            correlation_id = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString()
        });
    }
    private static void Add(AppDbContext db, string exchange, string key, object message)
    {
        if (!string.IsNullOrWhiteSpace(Broker)) db.Add(new ProposalOutboxEntry
        {
            Exchange = exchange,
            RoutingKey = key,
            Payload = JsonSerializer.Serialize(message)
        });
    }
}

/// <summary>Confirms durable publication before removing each transactionally recorded event.
/// Consumers use proposal/round and request IDs for idempotent handling after a restart.</summary>
public sealed class ProposalOutboxPublisher(IServiceScopeFactory scopes, ILogger<ProposalOutboxPublisher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var uri = ProposalDispatch.Broker;
        if (string.IsNullOrWhiteSpace(uri)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var events = await db.Set<ProposalOutboxEntry>().OrderBy(e => e.Id).Take(100).ToListAsync(ct);
                if (events.Count == 0) continue;
                var factory = new ConnectionFactory { Uri = new Uri(uri), RequestedConnectionTimeout = TimeSpan.FromSeconds(3) };
                using var connection = factory.CreateConnection();
                using var channel = connection.CreateModel();
                channel.ConfirmSelect();
                foreach (var group in events.GroupBy(e => e.Exchange)) Declare(channel, group.Key, group.First().RoutingKey == "dispatch");
                foreach (var entry in events)
                {
                    var props = channel.CreateBasicProperties();
                    props.Persistent = true; props.ContentType = "application/json"; props.MessageId = entry.Id.ToString();
                    channel.BasicPublish(entry.Exchange, entry.RoutingKey, props, Encoding.UTF8.GetBytes(entry.Payload));
                }
                channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
                var sent = events.Select(e => e.Id).ToArray();
                await db.Set<ProposalOutboxEntry>().Where(e => sent.Contains(e.Id)).ExecuteDeleteAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Credentials can occur in AMQP connection strings and exceptions.
                log.LogWarning("Proposal outbox delivery deferred ({ErrorType})", ex.GetType().Name);
            }
        }
    }

    private static void Declare(IModel channel, string exchange, bool proposals)
    {
        var dlx = exchange + ".dlx";
        var dead = exchange + ".dead";
        channel.ExchangeDeclare(dlx, ExchangeType.Direct, durable: true);
        channel.QueueDeclare(dead, durable: true, exclusive: false, autoDelete: false);
        channel.QueueBind(dead, dlx, "dead");
        channel.ExchangeDeclare(exchange, proposals ? ExchangeType.Direct : ExchangeType.Topic, durable: true);
        var args = new Dictionary<string, object> { ["x-dead-letter-exchange"] = dlx, ["x-dead-letter-routing-key"] = "dead" };
        var routes = proposals ? new[] { ("work", "dispatch") } : new[] { ("broadcast", "workflow.broadcast.#"), ("internal", "workflow.internal.#") };
        foreach (var (suffix, route) in routes)
        {
            var queue = exchange + "." + suffix;
            channel.QueueDeclare(queue, durable: true, exclusive: false, autoDelete: false, arguments: args);
            channel.QueueBind(queue, exchange, route);
        }
    }
}
