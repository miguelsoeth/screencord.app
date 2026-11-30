using System.Net.Http;
using ScreenCord.Contracts;
using ScreenCord.Infrastructure;
using ScreenCord.Localization;
using ScreenCord.Models;

namespace ScreenCord.Services;

/// <summary>
/// Conta sem Discord, na API central: nome de exibição, nome de usuário, e-mail e senha. O cadastro e a recuperação da senha mandam um
/// código ao e-mail; a sessão aberta pela API fica salva (<see cref="Security.IEmailSessionStore"/>).
/// </summary>
public interface IEmailAccountService
{
    /// <summary>Há uma conta com e-mail conectada (sessão salva e dentro da validade).</summary>
    Task<bool> HasSessionAsync(CancellationToken cancellationToken = default);

    /// <summary>Cria a conta e manda o código de confirmação; devolve o e-mail que o recebeu.</summary>
    Task<string> RegisterAsync(string name, string username, string email, string password, CancellationToken cancellationToken = default);

    /// <summary>Confirma o e-mail com o código e abre a sessão.</summary>
    Task VerifyAsync(string login, string code, CancellationToken cancellationToken = default);

    Task ResendCodeAsync(string login, CancellationToken cancellationToken = default);

    /// <summary>
    /// Entra com e-mail (ou nome de usuário) e senha. E-mail ainda não confirmado: <see cref="DiscordException"/> com
    /// <see cref="DiscordException.ErrorCode"/> <c>email_not_verified</c> (a API já mandou um código novo).
    /// </summary>
    Task SignInAsync(string login, string password, CancellationToken cancellationToken = default);

    Task ForgotPasswordAsync(string login, CancellationToken cancellationToken = default);

    /// <summary>Troca a senha com o código de recuperação e abre a sessão (as outras sessões da conta se encerram).</summary>
    Task ResetPasswordAsync(string login, string code, string newPassword, CancellationToken cancellationToken = default);

    Task<UserProfile> GetProfileAsync(CancellationToken cancellationToken = default);
}

public sealed class EmailAccountService(CentralApiClient api) : IEmailAccountService
{
    public const string NotVerified = "email_not_verified";

    public Task<bool> HasSessionAsync(CancellationToken cancellationToken = default) => api.HasEmailSessionAsync(cancellationToken);

    public async Task<string> RegisterAsync(string name, string username, string email, string password, CancellationToken cancellationToken = default)
    {
        var sent = await api.PostAnonymousAsync<EmailCodeSent>(
            "auth/email/register", new EmailRegisterRequest(name, username, email, password, Language), cancellationToken).ConfigureAwait(false);
        return sent?.Email ?? email;
    }

    public async Task VerifyAsync(string login, string code, CancellationToken cancellationToken = default) =>
        await StartAsync("auth/email/verify", new EmailVerifyRequest(login, code), cancellationToken).ConfigureAwait(false);

    public Task ResendCodeAsync(string login, CancellationToken cancellationToken = default) =>
        api.PostAnonymousAsync<object>("auth/email/resend", new EmailCodeRequest(login, Language), cancellationToken);

    public async Task SignInAsync(string login, string password, CancellationToken cancellationToken = default) =>
        await StartAsync("auth/email/login", new EmailLoginRequest(login, password, Language), cancellationToken).ConfigureAwait(false);

    public Task ForgotPasswordAsync(string login, CancellationToken cancellationToken = default) =>
        api.PostAnonymousAsync<object>("auth/email/forgot", new EmailCodeRequest(login, Language), cancellationToken);

    public async Task ResetPasswordAsync(string login, string code, string newPassword, CancellationToken cancellationToken = default) =>
        await StartAsync("auth/email/reset", new PasswordResetRequest(login, code, newPassword), cancellationToken).ConfigureAwait(false);

    public async Task<UserProfile> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        var me = await api.SendAsync<UserDto>(HttpMethod.Get, "me", null, cancellationToken).ConfigureAwait(false);
        var avatar = AvatarUrlBuilder.Build(new DiscordUser { Id = "0", Discriminator = "0" });
        // O Id do perfil é o do Discord (as salas locais o usam para a foto); a conta com e-mail fica com "0", a foto padrão.
        return new UserProfile("0", me.Username, me.GlobalName, "0", avatar, HasCustomAvatar: false);
    }

    private async Task StartAsync(string path, object body, CancellationToken cancellationToken)
    {
        var login = await api.PostAnonymousAsync<LoginResponse>(path, body, cancellationToken).ConfigureAwait(false)
            ?? throw CentralApiClient.Error(DiscordErrorKind.InvalidResponse, "A API central retornou um corpo vazio.");
        await api.StartEmailSessionAsync(login, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Os e-mails da API saem no idioma do aplicativo.</summary>
    private static string Language => Loc.Language switch
    {
        AppLanguage.English => "en",
        AppLanguage.Spanish => "es",
        _ => "pt",
    };
}
