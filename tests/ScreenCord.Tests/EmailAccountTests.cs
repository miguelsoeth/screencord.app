using System.Net;
using ScreenCord.Contracts;
using ScreenCord.Infrastructure;
using ScreenCord.Models;
using ScreenCord.Security;
using ScreenCord.Services;
using ScreenCord.Tests.Fakes;
using ScreenCord.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ScreenCord.Tests;

/// <summary>Sessão salva em memória (no app, cifrada com DPAPI).</summary>
public sealed class MemoryEmailSessionStore : IEmailSessionStore
{
    public EmailSession? Session { get; set; }

    public Task<EmailSession?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Session);

    public Task SaveAsync(EmailSession session, CancellationToken cancellationToken = default)
    {
        Session = session;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        Session = null;
        return Task.CompletedTask;
    }
}

/// <summary>Conta com e-mail simulada: cada operação pode ser trocada pelo teste.</summary>
public sealed class FakeEmailAccountService : IEmailAccountService
{
    public bool HasSession { get; set; }

    public List<string> Calls { get; } = [];

    public Func<Task> OnSignIn { get; set; } = () => Task.CompletedTask;

    public Func<Task> OnVerify { get; set; } = () => Task.CompletedTask;

    public Func<Task> OnRegister { get; set; } = () => Task.CompletedTask;

    public static UserProfile Profile { get; } = new("0", "dani", "Dani", "0", "https://cdn.discordapp.com/embed/avatars/0.png", HasCustomAvatar: false);

    public Task<bool> HasSessionAsync(CancellationToken cancellationToken = default) => Task.FromResult(HasSession);

    public async Task<string> RegisterAsync(string name, string username, string email, string password, CancellationToken cancellationToken = default)
    {
        Calls.Add($"register:{name}:{username}:{email}");
        await OnRegister();
        return email.ToLowerInvariant();
    }

    public async Task VerifyAsync(string login, string code, CancellationToken cancellationToken = default)
    {
        Calls.Add($"verify:{login}:{code}");
        await OnVerify();
        HasSession = true;
    }

    public Task ResendCodeAsync(string login, CancellationToken cancellationToken = default)
    {
        Calls.Add($"resend:{login}");
        return Task.CompletedTask;
    }

    public async Task SignInAsync(string login, string password, CancellationToken cancellationToken = default)
    {
        Calls.Add($"signin:{login}");
        await OnSignIn();
        HasSession = true;
    }

    public Task ForgotPasswordAsync(string login, CancellationToken cancellationToken = default)
    {
        Calls.Add($"forgot:{login}");
        return Task.CompletedTask;
    }

    public Task ResetPasswordAsync(string login, string code, string newPassword, CancellationToken cancellationToken = default)
    {
        Calls.Add($"reset:{login}:{code}");
        HasSession = true;
        return Task.CompletedTask;
    }

    public Task<UserProfile> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("profile");
        return Task.FromResult(Profile);
    }

    public static DiscordException Rejected(string code) =>
        new(DiscordErrorKind.Rejected, "texto da API") { Source = ErrorSource.CentralApi, ErrorCode = code };
}

public class EmailAccountViewModelTests
{
    private readonly FakeSessionManager _session = new();
    private readonly FakeProfileService _profile = new();
    private readonly FakeFriendsService _friends = new();
    private readonly FakeEmailAccountService _email = new();

    private MainViewModel Create(bool withEmail = true) =>
        new(
            _session,
            _profile,
            new FriendsViewModel(_friends),
            new GroupsViewModel(new FakeGroupsService(), new FakeGroupsRealtime(), new FakeScreenShareService(), new FakeScreenShareUi()),
            NullLogger<MainViewModel>.Instance,
            emailAccounts: withEmail ? _email : null);

    [Fact]
    public async Task SemServico_NaoOfereceEntrarComEmail()
    {
        var vm = Create(withEmail: false);
        await vm.InitializeAsync();

        Assert.False(vm.ShowEmailLink);
        Assert.False(vm.StartEmailCommand.CanExecute(null));
    }

    [Fact]
    public async Task Entrar_AbreASessaoComPerfilDaContaEAmigos()
    {
        var vm = Create();
        await vm.InitializeAsync();
        Assert.True(vm.ShowEmailLink);

        vm.StartEmailCommand.Execute(null);
        Assert.True(vm.IsEmailSignIn);
        Assert.False(vm.ShowConnectButton);
        vm.EmailLogin = "dani@exemplo.com";
        vm.EmailPassword = "senha-boa-123";
        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.True(vm.IsConnected);
        Assert.True(vm.IsEmailSession);
        Assert.False(vm.IsDiscordSession);
        Assert.True(vm.HasOnlineAccount);
        Assert.False(vm.RefreshProfileCommand.CanExecute(null));
        Assert.Equal("Dani", vm.Profile!.DisplayName);
        Assert.Equal(0, _profile.Calls); // o perfil do Discord não é consultado
        Assert.Equal("", vm.EmailPassword); // a senha sai da memória
        Assert.Equal(EmailStep.None, vm.EmailStep);
    }

    [Fact]
    public async Task EntrarSemCampos_MostraErroSemChamarAApi()
    {
        var vm = Create();
        vm.StartEmailCommand.Execute(null);

        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.Equal(Localization.Strings.EmailFillAllFields, vm.ErrorMessage);
        Assert.Empty(_email.Calls);
    }

    [Fact]
    public async Task SenhaErrada_MostraOTextoNoIdiomaDoApp()
    {
        _email.OnSignIn = () => throw FakeEmailAccountService.Rejected("invalid_credentials");
        var vm = Create();
        vm.StartEmailCommand.Execute(null);
        vm.EmailLogin = "dani";
        vm.EmailPassword = "errada-123";

        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.False(vm.IsConnected);
        Assert.Equal(Localization.Strings.EmailWrongCredentials, vm.ErrorMessage);
        Assert.True(vm.IsEmailSignIn);
    }

    [Fact]
    public async Task EntrarSemTerConfirmado_VaiParaOCodigoEConfirmarEntra()
    {
        _email.OnSignIn = () => throw FakeEmailAccountService.Rejected(EmailAccountService.NotVerified);
        var vm = Create();
        vm.StartEmailCommand.Execute(null);
        vm.EmailLogin = "@dani";
        vm.EmailPassword = "senha-boa-123";

        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.Equal(EmailStep.Verify, vm.EmailStep);
        Assert.True(vm.HasEmailInfo);
        Assert.False(vm.HasError);

        vm.EmailCode = "12a3 456"; // só dígitos ficam
        Assert.Equal("123456", vm.EmailCode);
        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.Contains("verify:@dani:123456", _email.Calls);
        Assert.True(vm.IsConnected);
    }

    [Fact]
    public async Task CriarConta_ValidaAntesEDepoisPedeOCodigo()
    {
        var vm = Create();
        vm.StartEmailCommand.Execute(null);
        vm.ShowEmailRegisterCommand.Execute(null);
        vm.EmailName = "Dani";
        vm.EmailUsername = "dani silva";
        vm.EmailAddress = "Dani@Exemplo.com";
        vm.EmailPassword = "senha-boa-123";

        await vm.SubmitEmailCommand.ExecuteAsync();
        Assert.Equal(Localization.Strings.EmailInvalidUsername, vm.ErrorMessage);
        Assert.Empty(_email.Calls);

        vm.EmailUsername = "@dani";
        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.Equal("register:Dani:@dani:Dani@Exemplo.com", Assert.Single(_email.Calls));
        Assert.Equal(EmailStep.Verify, vm.EmailStep);
        Assert.Equal("dani@exemplo.com", vm.EmailLogin);
        Assert.Equal("", vm.EmailPassword);
    }

    [Fact]
    public async Task CriarContaComEmailEmUso_MostraOErro()
    {
        _email.OnRegister = () => throw FakeEmailAccountService.Rejected("email_taken");
        var vm = Create();
        vm.ShowEmailRegisterCommand.Execute(null);
        vm.EmailName = "Dani";
        vm.EmailUsername = "dani";
        vm.EmailAddress = "dani@exemplo.com";
        vm.EmailPassword = "senha-boa-123";

        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.Equal(Localization.Strings.EmailTaken, vm.ErrorMessage);
        Assert.True(vm.IsEmailRegister);
    }

    [Fact]
    public async Task RecuperarSenha_PedeCodigoETrocaEntrando()
    {
        var vm = Create();
        vm.StartEmailCommand.Execute(null);
        vm.EmailLogin = "dani@exemplo.com";
        vm.ShowEmailForgotCommand.Execute(null);
        Assert.True(vm.IsEmailForgot);

        await vm.SubmitEmailCommand.ExecuteAsync();
        Assert.Equal(EmailStep.Reset, vm.EmailStep);

        vm.EmailCode = "654321";
        vm.EmailPassword = "curta";
        await vm.SubmitEmailCommand.ExecuteAsync();
        Assert.Equal(Localization.Strings.EmailInvalidPassword, vm.ErrorMessage);

        vm.EmailPassword = "senha-nova-456";
        await vm.ResendEmailCodeCommand.ExecuteAsync();
        await vm.SubmitEmailCommand.ExecuteAsync();

        Assert.Equal(["forgot:dani@exemplo.com", "forgot:dani@exemplo.com", "reset:dani@exemplo.com:654321", "profile"], _email.Calls);
        Assert.True(vm.IsConnected);
    }

    [Fact]
    public void Voltar_DoCodigoVaiParaEntrarEDeEntrarParaATelaInicial()
    {
        var vm = Create();
        vm.ShowEmailRegisterCommand.Execute(null);

        vm.CancelEmailCommand.Execute(null);
        Assert.True(vm.IsEmailSignIn);

        vm.CancelEmailCommand.Execute(null);
        Assert.False(vm.IsEmailForm);
        Assert.True(vm.ShowLoginChoices);
    }

    [Fact]
    public async Task SessaoSalva_EntraDiretoSemDiscord()
    {
        _email.HasSession = true;
        _session.HasSession = true; // mesmo com o Discord salvo, a conta com e-mail vale

        var vm = Create();
        await vm.InitializeAsync();

        Assert.True(vm.IsConnected);
        Assert.True(vm.IsEmailSession);
        Assert.Equal(0, _profile.Calls);
        Assert.Contains("profile", _email.Calls);
    }

    [Fact]
    public async Task Desconectar_EncerraNaApiSemMexerNoDiscord()
    {
        _email.HasSession = true;
        var vm = Create();
        await vm.InitializeAsync();

        await vm.ConfirmDisconnectCommand.ExecuteAsync();

        Assert.False(vm.IsConnected);
        Assert.False(vm.IsEmailSession);
        Assert.Equal(1, _friends.SignOutCount);
        Assert.Equal(0, _session.SignOutCount);
    }
}

public class EmailAccountServiceTests
{
    private const string BaseUrl = "http://localhost:5080";
    private static readonly Guid DaniId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private readonly StubHttpHandler _handler = new();
    private readonly MemoryEmailSessionStore _store = new();
    private readonly FakeSessionManager _discord = new();

    private CentralApiClient CreateClient() =>
        new(new StubHttpClientFactory(_handler), _discord, Options.Create(new ApiOptions { BaseUrl = BaseUrl }),
            NullLogger<CentralApiClient>.Instance, _store);

    private static string LoginJson(string token = "api-email-1") => $$$"""
        {"token":"{{{token}}}","expiresAtUtc":"2099-01-01T00:00:00+00:00","user":{"id":"{{{DaniId}}}","discordId":"0","username":"dani","globalName":"Dani","discriminator":"0","avatarHash":null,"relationship":"None","kind":"Email"}}
        """;

    [Fact]
    public async Task Entrar_GuardaASessaoEUsaOTokenNasChamadas()
    {
        var api = CreateClient();
        var service = new EmailAccountService(api);
        _handler.Enqueue(HttpStatusCode.OK, LoginJson());
        _handler.Enqueue(HttpStatusCode.OK, "[]");

        await service.SignInAsync("dani@exemplo.com", "senha-boa-123");
        await api.SendAsync<List<UserDto>>(HttpMethod.Get, "friends", null, CancellationToken.None);

        Assert.Equal("/auth/email/login", _handler.Requests[0].Uri.AbsolutePath);
        Assert.Null(_handler.Requests[0].Authorization);
        Assert.Contains("\"language\":\"pt\"", _handler.Requests[0].Body);
        Assert.Equal("Bearer api-email-1", _handler.Requests[1].Authorization);
        Assert.Equal("api-email-1", _store.Session!.Token);
        Assert.Equal(DaniId, _store.Session.UserId);
        Assert.True(api.IsEmailSession);
        Assert.Equal(DaniId, api.CurrentUserId);
    }

    [Fact]
    public async Task SessaoSalva_UsaOTokenSemLoginNoDiscord()
    {
        _store.Session = new EmailSession("api-email-salvo", DateTimeOffset.UtcNow.AddDays(10), DaniId);
        var api = CreateClient();
        _handler.Enqueue(HttpStatusCode.OK, "[]");

        Assert.True(await new EmailAccountService(api).HasSessionAsync());
        await api.SendAsync<List<UserDto>>(HttpMethod.Get, "friends", null, CancellationToken.None);

        var request = Assert.Single(_handler.Requests);
        Assert.Equal("Bearer api-email-salvo", request.Authorization);
    }

    [Fact]
    public async Task SessaoVencida_EhApagada()
    {
        _store.Session = new EmailSession("api-email-velho", DateTimeOffset.UtcNow.AddMinutes(-1), DaniId);

        Assert.False(await new EmailAccountService(CreateClient()).HasSessionAsync());
        Assert.Null(_store.Session);
    }

    [Fact]
    public async Task ApiRecusaASessao_ApagaASalvaENaoTentaODiscord()
    {
        _store.Session = new EmailSession("api-email-revogado", DateTimeOffset.UtcNow.AddDays(10), DaniId);
        var api = CreateClient();
        _handler.Enqueue(HttpStatusCode.Unauthorized);

        var ex = await Assert.ThrowsAsync<DiscordException>(() => api.SendAsync<List<UserDto>>(HttpMethod.Get, "friends", null, CancellationToken.None));

        Assert.Equal(DiscordErrorKind.Unauthorized, ex.Kind);
        Assert.Null(_store.Session);
        Assert.Single(_handler.Requests); // nenhum POST /auth/discord
        Assert.False(api.IsEmailSession);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_credentials")]
    [InlineData(HttpStatusCode.Forbidden, "email_not_verified")]
    [InlineData(HttpStatusCode.TooManyRequests, "account_locked")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "email_unavailable")]
    public async Task RecusaDaApi_TrazOCodigoDoErro(HttpStatusCode status, string code)
    {
        var service = new EmailAccountService(CreateClient());
        _handler.Enqueue(status, $$"""{"code":"{{code}}","message":"texto"}""");

        var ex = await Assert.ThrowsAsync<DiscordException>(() => service.SignInAsync("dani", "senha-boa-123"));

        Assert.Equal(DiscordErrorKind.Rejected, ex.Kind);
        Assert.Equal(code, ex.ErrorCode);
        Assert.Null(_store.Session);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"title":"Not Found","status":404}""")] // API sem estas rotas
    [InlineData(HttpStatusCode.BadRequest, """{"message":"texto sem código"}""")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    public async Task RecusaSemCodigo_ViraErroDaApi_SemLerOCorpoDuasVezes(HttpStatusCode status, string body)
    {
        // O corpo só pode ser lido uma vez: ler de novo estourava ObjectDisposedException em vez do erro da API.
        var service = new EmailAccountService(CreateClient());
        _handler.Enqueue(status, body);

        var ex = await Assert.ThrowsAsync<DiscordException>(() => service.RegisterAsync("Dani", "dani", "dani@exemplo.com", "senha-boa-123"));

        Assert.Null(ex.ErrorCode);
        Assert.Equal(status, ex.StatusCode);
    }

    [Fact]
    public async Task Cadastro_DevolveOEmailQueRecebeuOCodigo()
    {
        var service = new EmailAccountService(CreateClient());
        _handler.Enqueue(HttpStatusCode.Accepted, """{"email":"dani@exemplo.com"}""");

        var sentTo = await service.RegisterAsync("Dani", "dani", "Dani@Exemplo.com", "senha-boa-123");

        Assert.Equal("dani@exemplo.com", sentTo);
        Assert.Equal("/auth/email/register", _handler.Requests[0].Uri.AbsolutePath);
        Assert.Null(_store.Session);
    }

    [Fact]
    public async Task ReenvioSemCorpo_NaoFalha()
    {
        var service = new EmailAccountService(CreateClient());
        _handler.Enqueue(HttpStatusCode.Accepted);

        await service.ResendCodeAsync("dani");

        Assert.Equal("/auth/email/resend", Assert.Single(_handler.Requests).Uri.AbsolutePath);
    }

    [Fact]
    public async Task Sair_EncerraNaApiEApagaASessaoSalva()
    {
        _store.Session = new EmailSession("api-email-salvo", DateTimeOffset.UtcNow.AddDays(10), DaniId);
        var api = CreateClient();
        _handler.Enqueue(HttpStatusCode.NoContent);

        await api.SignOutAsync();

        var request = Assert.Single(_handler.Requests);
        Assert.Equal("/auth/logout", request.Uri.AbsolutePath);
        Assert.Equal("Bearer api-email-salvo", request.Authorization);
        Assert.Null(_store.Session);
    }

    [Fact]
    public async Task Perfil_UsaOMeEAFotoPadrao()
    {
        _store.Session = new EmailSession("api-email-salvo", DateTimeOffset.UtcNow.AddDays(10), DaniId);
        var service = new EmailAccountService(CreateClient());
        _handler.Enqueue(HttpStatusCode.OK, $$"""{"id":"{{DaniId}}","discordId":"0","username":"dani","globalName":"Dani","discriminator":"0","avatarHash":null,"relationship":"None","kind":"Email"}""");

        var profile = await service.GetProfileAsync();

        Assert.Equal("Dani", profile.DisplayName);
        Assert.Equal("@dani", profile.Handle);
        Assert.Equal("0", profile.Id);
        Assert.False(profile.HasCustomAvatar);
    }

    [Fact]
    public void ContaComEmail_AparecePelaVersaoComDiscordIdZero()
    {
        var person = CentralApiClient.ToPerson(DaniId, "0", "dani", "Dani", "0", null, RelationshipStatus.None);

        Assert.NotNull(person);
        Assert.Equal("Dani", person!.DisplayName);
    }
}
