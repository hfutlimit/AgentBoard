using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

internal sealed class ProjectScope(AppDbContext db, ICurrentUser actor)
{
    public IQueryable<int> Readable => db.Projects.Where(p => actor.IsAdmin ||
        db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == actor.UserId)).Select(p => p.Id);

    public IQueryable<int> Writable => Readable;

    public IQueryable<Document> Documents(bool write = false)
    {
        var projects = write ? Writable : Readable;
        return db.Documents.Where(d => projects.Contains(d.ProjectId));
    }
    public IQueryable<Proposal> Proposals(bool write = false)
    {
        var projects = write ? Writable : Readable;
        return db.Set<Proposal>().Where(p => projects.Contains(p.ProjectId));
    }
}
