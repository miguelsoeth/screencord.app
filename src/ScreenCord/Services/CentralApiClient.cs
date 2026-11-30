using ScreenCord.Localization;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ScreenCord.Contracts;
using ScreenCord.Infrastructure;
using ScreenCord.Models;
using ScreenCord.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ScreenCord.Services;

/// <summary>
/// Cliente da API central, compartilhado por amigos, grupos e a conexão em tempo real. O login na API
/// acontece sob demanda: o access token do Discord é trocado por um token de sessão da própria API,
/// mantido só em memória e renovado quando a API responde 401.
/// </summary>
public sealed class CentralApiClient
{
    public const string ClientName = "CentralApi";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ISessionManager _session;
    private readonly IOptions<ApiOptions> _options;
    private readonly ILogger<CentralApiClient> _logger;
    private readonly SemaphoreSlim _loginGate = new(1, 1);

    private readonly IEmailSessionStore? _emailSessions;

    private string? _apiToken;

    public CentralApiClient(
        IHttpClientFactory httpClientFactory,
        ISessionManager session,
        IOptions<ApiOptions> options,
        ILogger<CentralApiClient> logger,
        IEmailSessionStore? emailSessions = null)
    {
        _httpClientFactory = httpClientFactory;
        _session = session;
        _options = options;
        _logger = logger;
        _emailSessions = emailSessions;
    }

    /// <summary>
    /// A sessão é de uma conta com e-mail: o token vem do <see cref="IEmailSessionStore"/> (não há como refazer o login
    /// sozinho) e um 401 encerra a sessão em vez de tentar de novo.
    /// </summary>
    public bool IsEmailSession { get; private set; }

    public Uri BaseUri => _options.Value.GetBaseUri();

    /// <summary>
    /// A API não aceita mais esta versão do aplicativo (HTTP 426). Pode vir de qualquer thread;
    /// o argumento é o texto da API para o usuário.
    /// </summary>
    public event EventHandler<string>? ClientOutdated;

    /// <summary>Id do usuário na API central, conhecido depois do primeiro login na sessão.</summary>
    public Guid? CurrentUserId { get; private set; }

    public async Task<T> SendAsync<T>(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken,
        bool readBody = true)
        where T : class
    {
        var baseUri = BaseUri;

        for (var attempt = 0; ; attempt++)
        {
            var token = await GetApiTokenAsync(cancellationToken).ConfigureAwait(false);

            using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType());
            }

            using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);

            // Conta com e-mail: sem a senha não há como entrar de novo; a sessão salva deixa de valer.
            if (response.StatusCode == HttpStatusCode.Unauthorized && IsEmailSession)
            {
                await ForgetEmailSessionAsync(token).ConfigureAwait(false);
                throw Error(DiscordErrorKind.Unauthorized, "A API central recusou a sessão.", status: response.StatusCode);
            }

            // Sessão da API vencida ou revogada: refaz o login na API uma vez, sem envolver o usuário.
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                InvalidateToken(token);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw await CreateExceptionAsync(response, cancellationToken).ConfigureAwait(false);
            }

            if (!readBody)
            {
                return null!;
            }

            return await ReadJsonAsync<T>(response, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Token de sessão da API; faz o login com o token do Discord se ainda não houver um.</summary>
    public async Task<string> GetApiTokenAsync(CancellationToken cancellationToken = default)
    {
        if (_apiToken is { } cached)
        {
            return cached;
        }

        await _loginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_apiToken is { } existing)
            {
                return existing;
            }

            // Conta com e-mail: a sessão salva é o próprio token da API.
            if (await LoadEmailSessionAsync(cancellationToken).ConfigureAwait(false) is { } email)
            {
                _apiToken = email.Token;
                CurrentUserId = email.UserId;
                IsEmailSession = true;
                return email.Token;
            }

            var discordToken = await _session.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "auth/discord"))
            {
                Content = JsonContent.Create(new DiscordLoginRequest(discordToken)),
            };
            using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw await CreateExceptionAsync(response, cancellationToken).ConfigureAwait(false);
            }

            var login = await ReadJsonAsync<LoginResponse>(response, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(login.Token))
            {
                throw Error(DiscordErrorKind.InvalidResponse, "A API central não retornou um token de sessão.");
            }

            _logger.LogInformation("Sessão iniciada na API central; válida até {ExpiresAtUtc:O}.", login.ExpiresAtUtc);
            _apiToken = login.Token;
            CurrentUserId = login.User?.Id;
            return login.Token;
        }
        finally
        {
            _loginGate.Release();
        }
    }

    /// <summary><c>GET /health</c>, sem sessão: se a API responde e qual a versão dela (tela "Sobre").</summary>
    public async Task<ApiHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, "health"));
        using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateExceptionAsync(response, cancellationToken).ConfigureAwait(false);
        }

        return await ReadJsonAsync<ApiHealth>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Descarta o token se ele ainda for o atual (a API o recusou).</summary>
    public void InvalidateToken(string token) => Interlocked.CompareExchange(ref _apiToken, null, token);

    /// <summary>Há uma sessão salva de conta com e-mail, ainda dentro da validade.</summary>
    public async Task<bool> HasEmailSessionAsync(CancellationToken cancellationToken = default) =>
        await LoadEmailSessionAsync(cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Guarda a sessão que a API abriu para a conta com e-mail (login, confirmação ou troca de senha).</summary>
    public async Task StartEmailSessionAsync(LoginResponse login, CancellationToken cancellationToken = default)
    {
        if (_emailSessions is null)
        {
            throw Error(DiscordErrorKind.Configuration, "Contas com e-mail não estão disponíveis neste modo.");
        }

        if (string.IsNullOrEmpty(login.Token) || login.User is null || login.User.Id == Guid.Empty)
        {
            throw Error(DiscordErrorKind.InvalidResponse, "A API central não retornou um token de sessão.");
        }

        await _emailSessions.SaveAsync(new EmailSession(login.Token, login.ExpiresAtUtc, login.User.Id), cancellationToken).ConfigureAwait(false);
        await _loginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _apiToken = login.Token;
            CurrentUserId = login.User.Id;
            IsEmailSession = true;
        }
        finally
        {
            _loginGate.Release();
        }

        _logger.LogInformation("Sessão da conta com e-mail iniciada; válida até {ExpiresAtUtc:O}.", login.ExpiresAtUtc);
    }

    /// <summary>
    /// <c>POST</c> sem sessão (rotas <c>/auth/email/*</c>). Qualquer recusa da API vira <see cref="DiscordErrorKind.Rejected"/>
    /// com o <see cref="DiscordException.ErrorCode"/> da API (ex.: <c>invalid_credentials</c>, <c>email_not_verified</c>), para
    /// a tela mostrar o texto no idioma do aplicativo.
    /// </summary>
    public async Task<T?> PostAnonymousAsync<T>(string path, object body, CancellationToken cancellationToken = default)
        where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, path))
        {
            Content = JsonContent.Create(body, body.GetType()),
        };
        using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response.StatusCode == HttpStatusCode.Accepted && typeof(T) == typeof(object)
                ? null
                : await ReadJsonAsync<T>(response, cancellationToken).ConfigureAwait(false);
        }

        if ((int)response.StatusCode is (>= 400 and < 500 and not 426) or 503)
        {
            var error = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
            if (error is { Code.Length: > 0 and <= 64 })
            {
                throw new DiscordException(DiscordErrorKind.Rejected, error.Message is { Length: > 0 and <= 300 } ? error.Message : error.Code)
                {
                    Source = ErrorSource.CentralApi,
                    StatusCode = response.StatusCode,
                    ErrorCode = error.Code,
                }.WithTrace(TraceIdOf(response));
            }

            // O corpo já foi lido (sem código, ex.: uma API sem estas rotas): não dá para ler de novo.
            throw CreateException(response, error);
        }

        throw await CreateExceptionAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        var token = _apiToken;
        var wasEmail = IsEmailSession;
        ForgetSession();
        if (_emailSessions is not null && (wasEmail || token is null))
        {
            // Sem token em memória a sessão salva pode nem ter sido carregada ainda: carrega para encerrá-la na API também.
            token ??= (await LoadEmailSessionAsync(cancellationToken).ConfigureAwait(false))?.Token;
            await _emailSessions.ClearAsync(CancellationToken.None).ConfigureAwait(false);
        }

        if (token is null)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "auth/logout"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (DiscordException ex)
        {
            _logger.LogWarning("Não foi possível encerrar a sessão na API central ({Kind}).", ex.Kind);
        }
    }

    private async Task<EmailSession?> LoadEmailSessionAsync(CancellationToken cancellationToken)
    {
        if (_emailSessions is null || await _emailSessions.LoadAsync(cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return null;
        }

        if (session.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            return session;
        }

        await _emailSessions.ClearAsync(CancellationToken.None).ConfigureAwait(false);
        return null;
    }

    /// <summary>A API recusou o token da conta com e-mail: apaga a sessão salva (se ainda for a mesma).</summary>
    private async Task ForgetEmailSessionAsync(string token)
    {
        if (Interlocked.CompareExchange(ref _apiToken, null, token) != token)
        {
            return;
        }

        IsEmailSession = false;
        CurrentUserId = null;
        if (_emailSessions is not null && (await _emailSessions.LoadAsync(CancellationToken.None).ConfigureAwait(false))?.Token == token)
        {
            await _emailSessions.ClearAsync(CancellationToken.None).ConfigureAwait(false);
        }

        _logger.LogWarning("A API central recusou a sessão da conta com e-mail; é preciso entrar de novo.");
    }

    public void ForgetSession()
    {
        _apiToken = null;
        CurrentUserId = null;
        IsEmailSession = false;
    }

    public static List<Person> ToPeople(IEnumerable<UserDto>? users)
    {
        var people = new List<Person>();
        foreach (var user in users ?? [])
        {
            if (user is not null && ToPerson(user.Id, user.DiscordId, user.Username, user.GlobalName, user.Discriminator, user.AvatarHash, user.Relationship) is { } person)
            {
                people.Add(person);
            }
        }

        return people;
    }

    public static List<Person> ToPeople(IEnumerable<PresenceUserDto>? users)
    {
        var people = new List<Person>();
        foreach (var user in users ?? [])
        {
            if (user is not null && ToPerson(user.Id, user.DiscordId, user.Username, user.GlobalName, user.Discriminator, user.AvatarHash, RelationshipStatus.None) is { } person)
            {
                people.Add(person);
            }
        }

        return people;
    }

    /// <summary>Os dados vêm do servidor, mas vão para a tela e para URLs: são validados mesmo assim.</summary>
    public static Person? ToPerson(
        Guid id,
        string? discordId,
        string? username,
        string? globalName,
        string? discriminator,
        string? avatarHash,
        RelationshipStatus relationship)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(username) || !ulong.TryParse(discordId, out _))
        {
            return null;
        }

        var avatarUrl = AvatarUrlBuilder.Build(
            new DiscordUser { Id = discordId, Avatar = avatarHash, Discriminator = discriminator },
            size: 64);
        return new Person(id, discordId, username, globalName, avatarUrl, relationship);
    }

    /// <summary>Avisa que a API recusou esta versão; chamado também pelo hub e pelo canal de mídia.</summary>
    public DiscordException ReportOutdated(string? message = null, Exception? inner = null)
    {
        message = string.IsNullOrWhiteSpace(message) || message.Length > 300 ? OutdatedMessage : message;
        _logger.LogWarning("A API central não aceita mais a versão {Version} do aplicativo.", AppVersion.Current);
        ClientOutdated?.Invoke(this, message);
        return Error(DiscordErrorKind.ClientOutdated, message, inner, HttpStatusCode.UpgradeRequired);
    }

    public static string OutdatedMessage => Strings.ClientOutdated;

    public static DiscordException Error(DiscordErrorKind kind, string message, Exception? inner = null, HttpStatusCode? status = null) =>
        new(kind, message, inner) { Source = ErrorSource.CentralApi, StatusCode = status };

    private async Task<HttpResponseMessage> SendCoreAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.TryAddWithoutValidation(ClientVersionContract.Header, AppVersion.Current);
        // Um trace por requisição (W3C traceparent): a API o usa no log e no painel, e o erro do aplicativo o leva junto.
        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        request.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId}-{ActivitySpanId.CreateRandom().ToHexString()}-01");
        try
        {
            var response = await _httpClientFactory.CreateClient(ClientName).SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.RequestMessage ??= request;
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw Error(DiscordErrorKind.Timeout, "Tempo limite excedido ao contatar a API central.", ex).WithTrace(traceId);
        }
        catch (HttpRequestException ex)
        {
            throw Error(DiscordErrorKind.Network, "Falha de rede ao contatar a API central.", ex).WithTrace(traceId);
        }
    }

    private static string? TraceIdOf(HttpResponseMessage response) =>
        response.RequestMessage?.Headers.TryGetValues("traceparent", out var values) == true && values.FirstOrDefault()?.Split('-') is [_, var traceId, ..]
            ? traceId
            : null;

    private async Task<DiscordException> CreateExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        // Só os 4xx (fora 401 e 429) têm um corpo de erro útil; o corpo só pode ser lido uma vez.
        var status = (int)response.StatusCode;
        var error = status is >= 400 and < 500 and not 401 and not 429
            ? await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false)
            : null;
        return CreateException(response, error);
    }

    /// <summary>
    /// O corpo de erro da API (<see cref="ErrorResponse"/>), se houver. O stream da resposta só pode ser lido uma vez:
    /// quem já leu passa o resultado ao <see cref="CreateException"/> em vez de ler de novo.
    /// </summary>
    private static async Task<ErrorResponse?> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ErrorResponse>(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or NotSupportedException)
        {
            return null;
        }
    }

    private DiscordException CreateException(HttpResponseMessage response, ErrorResponse? error) =>
        CreateExceptionCore(response.StatusCode, error).WithTrace(TraceIdOf(response));

    private DiscordException CreateExceptionCore(HttpStatusCode status, ErrorResponse? error)
    {
        if (status == HttpStatusCode.Unauthorized)
        {
            return Error(DiscordErrorKind.Unauthorized, "A API central recusou a sessão.", status: status);
        }

        if (status == HttpStatusCode.TooManyRequests)
        {
            return Error(DiscordErrorKind.RateLimited, "Limite de requisições da API central atingido.", status: status);
        }

        if ((int)status >= 500)
        {
            return Error(DiscordErrorKind.ServiceUnavailable, $"A API central está indisponível (HTTP {(int)status}).", status: status);
        }

        // Erros 4xx trazem um texto próprio para exibição (ex.: "Vocês já são amigos.").
        if (status == HttpStatusCode.UpgradeRequired)
        {
            return ReportOutdated(error?.Message);
        }

        return error is { Message.Length: > 0 and <= 300 }
            ? new DiscordException(DiscordErrorKind.Rejected, error.Message) { Source = ErrorSource.CentralApi, StatusCode = status, ErrorCode = error.Code }
            : Error(DiscordErrorKind.Unexpected, $"Resposta inesperada da API central (HTTP {(int)status}).", status: status);
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false)
                ?? throw Error(DiscordErrorKind.InvalidResponse, "A API central retornou um corpo vazio.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw Error(DiscordErrorKind.InvalidResponse, "A API central retornou um corpo inválido.", ex);
        }
    }
}
