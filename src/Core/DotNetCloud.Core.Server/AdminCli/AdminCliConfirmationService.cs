using System.Security.Cryptography;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>
/// Issues and validates short-lived single-use confirmation tokens for destructive Admin CLI
/// commands. Tokens are bound to the admin user id and the normalized command line.
/// </summary>
public sealed class AdminCliConfirmationService
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, PendingToken> _tokens = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Issues a confirmation token for a destructive command.</summary>
    public string Issue(Guid userId, string normalizedCommand)
    {
        Prune();

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        lock (_gate)
        {
            _tokens[token] = new PendingToken(userId, normalizedCommand, DateTimeOffset.UtcNow + TokenLifetime);
        }

        return token;
    }

    /// <summary>Consumes a token; returns <see langword="false"/> when missing, expired or mismatched.</summary>
    public bool TryConsume(Guid userId, string normalizedCommand, string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        Prune();
        lock (_gate)
        {
            if (!_tokens.TryGetValue(token, out var pending))
            {
                return false;
            }

            _tokens.Remove(token);
            return pending.UserId == userId
                && pending.ExpiresAtUtc > DateTimeOffset.UtcNow
                && string.Equals(pending.Command, normalizedCommand, StringComparison.Ordinal);
        }
    }

    private void Prune()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (_tokens.Count == 0)
            {
                return;
            }

            var expired = _tokens
                .Where(kvp => kvp.Value.ExpiresAtUtc <= now)
                .Select(kvp => kvp.Key)
                .ToList();
            foreach (var key in expired)
            {
                _tokens.Remove(key);
            }
        }
    }

    private sealed record PendingToken(Guid UserId, string Command, DateTimeOffset ExpiresAtUtc);
}
