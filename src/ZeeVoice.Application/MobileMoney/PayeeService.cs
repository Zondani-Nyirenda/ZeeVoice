using Microsoft.EntityFrameworkCore;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Application.MobileMoney;

public sealed record PayeeDto(Guid Id, string Name, string RecipientAccount, string? ProviderCode, int TimesUsed, DateTimeOffset LastUsedAt);

/// <summary>Result of resolving a spoken name: exactly one match, several (ask which), or none (ask for the number).</summary>
public sealed record PayeeMatch(PayeeDto? Single, IReadOnlyList<PayeeDto> Candidates);

public interface IPayeeService
{
    Task<PayeeMatch> FindAsync(Guid userId, string name, CancellationToken ct);
    Task<IReadOnlyList<PayeeDto>> ListAsync(Guid userId, CancellationToken ct);
    Task<bool> DeleteAsync(Guid userId, Guid payeeId, CancellationToken ct);
    /// <summary>Called after a transfer succeeds. Adds the change to the caller's unit of work; does not save.</summary>
    Task RecordSuccessfulTransferAsync(TransactionRequest tx, CancellationToken ct);
}

public sealed class PayeeService(IAppDbContext db) : IPayeeService
{
    public async Task<PayeeMatch> FindAsync(Guid userId, string name, CancellationToken ct)
    {
        var n = Payee.Normalize(name);
        if (n.Length == 0) return new(null, []);

        var rows = await db.Payees.AsNoTracking().Where(p => p.UserId == userId).ToListAsync(ct);
        // Exact name first, then a whole-word match ("mary" finds "mary banda"), most-used first.
        var exact = rows.Where(p => p.NormalizedName == n).ToList();
        var matches = exact.Count > 0
            ? exact
            : rows.Where(p => p.NormalizedName.Split(' ').Contains(n) || p.NormalizedName.StartsWith(n + " ")).ToList();
        var dtos = matches.OrderByDescending(p => p.TimesUsed).ThenByDescending(p => p.LastUsedAt).Select(ToDto).ToList();
        var distinctNumbers = dtos.Select(d => d.RecipientAccount).Distinct().Count();
        return new(distinctNumbers == 1 ? dtos[0] : null, dtos);
    }

    public async Task<IReadOnlyList<PayeeDto>> ListAsync(Guid userId, CancellationToken ct) =>
        (await db.Payees.AsNoTracking().Where(p => p.UserId == userId)
            .OrderByDescending(p => p.LastUsedAt).Take(200).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<bool> DeleteAsync(Guid userId, Guid payeeId, CancellationToken ct)
    {
        var p = await db.Payees.FirstOrDefaultAsync(x => x.Id == payeeId && x.UserId == userId, ct);
        if (p is null) return false;
        db.Payees.Remove(p);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task RecordSuccessfulTransferAsync(TransactionRequest tx, CancellationToken ct)
    {
        if (tx.Type != TransactionType.Transfer || string.IsNullOrWhiteSpace(tx.RecipientName)) return;
        var normalized = Payee.Normalize(tx.RecipientName);
        var existing = await db.Payees.FirstOrDefaultAsync(
            p => p.UserId == tx.UserId && p.RecipientAccount == tx.RecipientAccount && p.NormalizedName == normalized, ct);
        if (existing is null)
        {
            db.Payees.Add(new Payee
            {
                UserId = tx.UserId, Name = tx.RecipientName.Trim(), NormalizedName = normalized,
                RecipientAccount = tx.RecipientAccount, ProviderCode = tx.ProviderCode, TimesUsed = 1
            });
        }
        else
        {
            existing.TimesUsed++;
            existing.LastUsedAt = DateTimeOffset.UtcNow;
            existing.ProviderCode = tx.ProviderCode;
        }
    }

    private static PayeeDto ToDto(Payee p) => new(p.Id, p.Name, p.RecipientAccount, p.ProviderCode, p.TimesUsed, p.LastUsedAt);
}
