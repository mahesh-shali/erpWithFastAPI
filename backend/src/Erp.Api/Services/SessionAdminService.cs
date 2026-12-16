using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

/// <summary>
/// Master › Active Sessions: who is signed in to the organization, and ending those sessions after an incident.
/// Same hierarchy as the Users master (only roles below your own, plus your own other devices), except that a
/// SuperAdmin may end another SuperAdmin's sessions: a hijacked owner account must be stoppable.
/// user_sessions has no tenant query filter, so every query here filters on the caller's organization itself.
/// </summary>
public interface ISessionAdminService
{
    Task<PagedResult<OrgSessionDto>> ListAsync(string? search, int page, int pageSize, CancellationToken ct);
    Task RevokeAsync(Guid sessionId, CancellationToken ct);
    /// <summary>Ends every session of a user and forgets their remembered 2FA devices.</summary>
    Task<int> RevokeUserAsync(Guid userId, CancellationToken ct);
    /// <summary>Emergency: the same for everyone the caller may sign out. The caller's current session stays.</summary>
    Task<int> RevokeEveryoneAsync(CancellationToken ct);
}

public sealed class SessionAdminService(ErpDbContext db, ITenantContext tenant, ISessionService sessions,
    IHttpContextAccessor http, TimeProvider clock, ILogger<SessionAdminService> log) : ISessionAdminService
{
    private const string Reason = "revoked_by_admin";

    private Guid? CurrentSession =>
        Guid.TryParse(http.HttpContext?.User.FindFirst(AuthClaims.SessionId)?.Value, out var id) ? id : null;

    private IQueryable<UserSession> Active()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.UserSessions.Where(s => s.OrganizationId == tenant.OrganizationId && s.RevokedAt == null && s.ExpiresAt > now);
    }

    public async Task<PagedResult<OrgSessionDto>> ListAsync(string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Clamp(page, 1, 1_000_000);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var actor = await ActorAsync(ct);
        var current = CurrentSession;

        var q = Active().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            q = q.Where(s => s.User!.FullName.ToLower().Contains(term) || s.User.Email.ToLower().Contains(term)
                             || (s.IpAddress != null && s.IpAddress.Contains(term)));
        }
        var total = await q.LongCountAsync(ct);
        var rows = await q.Include(s => s.User!).ThenInclude(u => u.Role)
            .OrderByDescending(s => s.LastSeenAt).ThenBy(s => s.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<OrgSessionDto>(rows.Select(s => new OrgSessionDto(s.Id, s.UserId, s.User!.FullName, s.User.Email,
            s.User.Role!.Name, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.IpAddress, s.UserAgent, s.Id == current,
            s.Id != current && MayRevoke(actor, s.User))).ToList(), page, pageSize, total);
    }

    public async Task RevokeAsync(Guid sessionId, CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        var session = await Active().AsNoTracking().Include(s => s.User!).ThenInclude(u => u.Role)
                          .FirstOrDefaultAsync(s => s.Id == sessionId, ct)
                      ?? throw new NotFoundException("This session has already ended.");
        if (session.Id == CurrentSession) throw new DomainException("This is your current session. Use Sign out instead.");
        EnsureMayRevoke(actor, session.User!);
        await sessions.RevokeManyAsync([session.Id], Reason, ct);
        log.LogWarning("User {Actor} ended session {SessionId} of user {UserId}", actor.Id, session.Id, session.UserId);
    }

    public async Task<int> RevokeUserAsync(Guid userId, CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        var target = await db.Users.AsNoTracking().Include(u => u.Role)
                         .FirstOrDefaultAsync(u => u.Id == userId && u.OrganizationId == tenant.OrganizationId, ct)
                     ?? throw new NotFoundException("User not found.");
        EnsureMayRevoke(actor, target);
        return await EndAsync(actor, [target.Id], ct);
    }

    public async Task<int> RevokeEveryoneAsync(CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        var users = await db.Users.AsNoTracking().Include(u => u.Role)
            .Where(u => u.OrganizationId == tenant.OrganizationId).ToListAsync(ct);
        return await EndAsync(actor, users.Where(u => MayRevoke(actor, u)).Select(u => u.Id).ToList(), ct);
    }

    private async Task<int> EndAsync(User actor, List<Guid> userIds, CancellationToken ct)
    {
        var current = CurrentSession;
        // Remembered devices first: otherwise a known password could sign in again without the 2FA code.
        await db.TrustedDevices.Where(d => userIds.Contains(d.UserId)).ExecuteDeleteAsync(ct);
        var ids = await Active().Where(s => userIds.Contains(s.UserId) && s.Id != current).Select(s => s.Id).ToListAsync(ct);
        await sessions.RevokeManyAsync(ids, Reason, ct);
        log.LogWarning("User {Actor} ended {Count} sessions of {Users} user(s)", actor.Id, ids.Count, userIds.Count);
        return ids.Count;
    }

    private async Task<User> ActorAsync(CancellationToken ct) =>
        await db.Users.AsNoTracking().Include(u => u.Role)
            .FirstOrDefaultAsync(u => u.Id == tenant.UserId && u.OrganizationId == tenant.OrganizationId, ct)
        ?? throw new ForbiddenException("Unknown caller.");

    private static bool MayRevoke(User actor, User target) =>
        actor.Id == target.Id || actor.Role!.Name == Roles.SuperAdmin || target.Role!.Level < actor.Role.Level;

    private static void EnsureMayRevoke(User actor, User target)
    {
        if (!MayRevoke(actor, target))
            throw new ForbiddenException($"A {actor.Role!.Name} can't sign out a {target.Role!.Name}.");
    }
}
