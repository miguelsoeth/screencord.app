using System.IO;

namespace ScreenCord.Security;

/// <summary>Sessão da API de uma conta com e-mail: o token e o id do usuário.</summary>
public sealed record EmailSession(string Token, DateTimeOffset ExpiresAtUtc, Guid UserId)
{
    // Evita vazamento acidental do token via ToString() gerado pelo record (logs, depurador, interpolação).
    public override string ToString() => $"EmailSession {{ ExpiresAtUtc = {ExpiresAtUtc:O} }}";
}

/// <summary>
/// Guarda a sessão da conta com e-mail. Diferente da conta do Discord, não dá para refazer o login sozinho (seria
/// preciso a senha), então o token da API fica salvo, cifrado com DPAPI.
/// </summary>
public interface IEmailSessionStore
{
    Task<EmailSession?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(EmailSession session, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>Mesmo arquivo cifrado do <see cref="DpapiTokenStore"/>, em outro caminho (o id do usuário vai no campo do escopo).</summary>
public sealed class DpapiEmailSessionStore(ITokenStore inner) : IEmailSessionStore
{
    public DpapiEmailSessionStore()
        : this(new DpapiTokenStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenCord", "email-session.dat")))
    {
    }

    public async Task<EmailSession?> LoadAsync(CancellationToken cancellationToken = default) =>
        await inner.LoadAsync(cancellationToken).ConfigureAwait(false) is { } stored && Guid.TryParse(stored.Scope, out var userId)
            ? new EmailSession(stored.AccessToken, stored.ExpiresAtUtc, userId)
            : null;

    public Task SaveAsync(EmailSession session, CancellationToken cancellationToken = default) =>
        inner.SaveAsync(new TokenSession(session.Token, null, session.ExpiresAtUtc, session.UserId.ToString()), cancellationToken);

    public Task ClearAsync(CancellationToken cancellationToken = default) => inner.ClearAsync(cancellationToken);
}
