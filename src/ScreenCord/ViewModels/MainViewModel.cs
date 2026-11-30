using ScreenCord.Localization;
using ScreenCord.Infrastructure;
using ScreenCord.Local;
using ScreenCord.Models;
using ScreenCord.Security;
using ScreenCord.Services;
using Microsoft.Extensions.Logging;

namespace ScreenCord.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ISessionManager _session;
    private readonly IProfileService _profileService;
    private readonly ILogger<MainViewModel> _logger;

    private CancellationTokenSource? _signInCancellation;
    private bool _isInitializing = true;
    private bool _isConnected;
    private bool _isSigningIn;
    private bool _isRefreshing;
    private bool _isConfirmingDisconnect;
    private UserProfile? _profile;
    private string? _errorMessage;
    private readonly ILocalRooms? _localRooms;
    private readonly ILocalIdentityStore? _localIdentity;
    private readonly IBrowserLauncher? _browser;
    private readonly IProfileSync? _profileSync;
    private bool _isLocalSession;
    private bool _isLoadingProfile;
    private bool _isLocalForm;
    private string _localName = "";
    private string? _pendingInviteLink;

    public MainViewModel(
        ISessionManager session,
        IProfileService profileService,
        FriendsViewModel friends,
        GroupsViewModel groups,
        ILogger<MainViewModel> logger,
        ILocalRooms? localRooms = null,
        ILocalIdentityStore? localIdentity = null,
        IBrowserLauncher? browser = null,
        AboutViewModel? about = null,
        IProfileSync? profileSync = null,
        IEmailAccountService? emailAccounts = null)
    {
        _emailAccounts = emailAccounts;
        _profileSync = profileSync;
        _browser = browser;
        About = about;
        _localRooms = localRooms;
        _localIdentity = localIdentity;
        _session = session;
        _profileService = profileService;
        _logger = logger;
        Friends = friends;
        Groups = groups;
        groups.InviteRequested += friends.OpenInvite;
        groups.Reconnected += () => _ = RetryProfileAsync();

        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => !IsConnected && !IsInitializing);
        CancelConnectCommand = new RelayCommand(() => _signInCancellation?.Cancel(), () => IsSigningIn);
        RefreshProfileCommand = new AsyncRelayCommand(RefreshProfileAsync, () => IsConnected && IsDiscordSession && !IsRefreshing);
        DisconnectCommand = new RelayCommand(() => IsConfirmingDisconnect = true, () => IsConnected && !IsConfirmingDisconnect);
        ConfirmDisconnectCommand = new AsyncRelayCommand(ConfirmDisconnectAsync, () => IsConnected);
        CancelDisconnectCommand = new RelayCommand(() => IsConfirmingDisconnect = false, () => IsConfirmingDisconnect);
        StartLocalCommand = new RelayCommand(StartLocal, () => ShowConnectButton && CanUseLocal);
        CancelLocalCommand = new RelayCommand(() => IsLocalForm = false);
        ConfirmLocalCommand = new AsyncRelayCommand(ConfirmLocalAsync);
        OpenSupportCommand = new RelayCommand(OpenSupport, () => _browser is not null);

        StartEmailCommand = new RelayCommand(() => OpenEmailStep(EmailStep.SignIn), () => ShowConnectButton && CanUseEmail);
        ShowEmailSignInCommand = new RelayCommand(() => OpenEmailStep(EmailStep.SignIn));
        ShowEmailRegisterCommand = new RelayCommand(() => OpenEmailStep(EmailStep.Register));
        ShowEmailForgotCommand = new RelayCommand(() => OpenEmailStep(EmailStep.Forgot));
        CancelEmailCommand = new RelayCommand(CancelEmail);
        SubmitEmailCommand = new AsyncRelayCommand(SubmitEmailAsync, () => !IsEmailBusy);
        ResendEmailCodeCommand = new AsyncRelayCommand(ResendEmailCodeAsync, () => !IsEmailBusy);
    }

    /// <summary>
    /// Link de convite de sala local recebido ao abrir o app ou de outra instância. Antes de escolher o modo (login do
    /// Discord ou "Usar sem conta"), fica guardado e vai para a tela de grupos depois do login.
    /// </summary>
    public void HandleInviteLink(string link)
    {
        _pendingInviteLink = link;
        OnPropertyChanged(nameof(HasPendingInvite));
        OnPropertyChanged(nameof(LoginHintText));
        DeliverPendingInvite();
    }

    /// <summary>Há um convite esperando o login (a tela inicial avisa).</summary>
    public bool HasPendingInvite => _pendingInviteLink is not null;

    /// <summary>Aviso na tela inicial quando há um convite esperando (ele abre depois de entrar); sem convite, nada.</summary>
    public string? LoginHintText => HasPendingInvite ? Strings.PendingInviteLoginHint : null;

    private void DeliverPendingInvite()
    {
        if (_pendingInviteLink is not { } link || !IsConnected || IsRefreshing)
        {
            return;
        }

        _pendingInviteLink = null;
        OnPropertyChanged(nameof(HasPendingInvite));
        OnPropertyChanged(nameof(LoginHintText));
        Groups.OfferInvite(link);
    }

    /// <summary>Janela "Sobre", aberta pelo menu de configurações (no login e no cabeçalho).</summary>
    public AboutViewModel? About { get; }

    /// <summary>Página de apoio ao projeto no Ko-fi.</summary>
    public static readonly Uri SupportUrl = new("https://ko-fi.com/miguelsoeth");

    /// <summary>Abre a página do Ko-fi no navegador (no login e no cabeçalho da tela principal).</summary>
    public RelayCommand OpenSupportCommand { get; }

    private void OpenSupport()
    {
        try
        {
            _browser?.Open(SupportUrl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Falha ao abrir a página de apoio ({ExceptionType}).", ex.GetType().Name);
        }
    }

    /// <summary>Abre o "Usar sem conta": só o nome, e o app entra nas salas locais.</summary>
    public RelayCommand StartLocalCommand { get; }

    public RelayCommand CancelLocalCommand { get; }

    public AsyncRelayCommand ConfirmLocalCommand { get; }

    public bool CanUseLocal => _localRooms is not null && _localIdentity is not null;

    /// <summary>Em uso sem conta do Discord: só as salas locais, sem amigos nem grupos da API.</summary>
    public bool IsLocalSession
    {
        get => _isLocalSession;
        private set
        {
            if (SetProperty(ref _isLocalSession, value))
            {
                OnSessionKindChanged();
            }
        }
    }

    /// <summary>Conectado com a conta do Discord (o perfil se atualiza com ele).</summary>
    public bool IsDiscordSession => !IsLocalSession && !IsEmailSession;

    /// <summary>Conta na API central (Discord ou e-mail): tem amigos e grupos online.</summary>
    public bool HasOnlineAccount => !IsLocalSession;

    public string AccountStatusText => IsLocalSession ? Strings.NoAccountLocalOnly : Strings.AccountConnected;

    private void OnSessionKindChanged()
    {
        OnPropertyChanged(nameof(IsDiscordSession));
        OnPropertyChanged(nameof(HasOnlineAccount));
        OnPropertyChanged(nameof(AccountStatusText));
        RefreshProfileCommand.NotifyCanExecuteChanged();
    }

    /// <summary>A tela inicial mostra o campo de nome do "Usar sem conta".</summary>
    public bool IsLocalForm
    {
        get => _isLocalForm;
        private set
        {
            if (SetProperty(ref _isLocalForm, value))
            {
                OnPropertyChanged(nameof(ShowConnectButton));
                OnPropertyChanged(nameof(ShowLocalLink));
                StartLocalCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowLocalLink => ShowConnectButton && CanUseLocal;

    public string LocalName
    {
        get => _localName;
        set => SetProperty(ref _localName, value ?? "");
    }

    public static int MaxLocalNameLength => LocalMember.MaxNameLength;

    public FriendsViewModel Friends { get; }

    /// <summary>Grupos de presença em tempo real, na lateral direita.</summary>
    public GroupsViewModel Groups { get; }

    public AsyncRelayCommand ConnectCommand { get; }

    public RelayCommand CancelConnectCommand { get; }

    public AsyncRelayCommand RefreshProfileCommand { get; }

    /// <summary>Abre a confirmação de desconexão.</summary>
    public RelayCommand DisconnectCommand { get; }

    /// <summary>Desconecta de fato, depois da confirmação.</summary>
    public AsyncRelayCommand ConfirmDisconnectCommand { get; }

    public RelayCommand CancelDisconnectCommand { get; }

    /// <summary>Verdadeiro enquanto a janela de confirmação de desconexão está aberta.</summary>
    public bool IsConfirmingDisconnect
    {
        get => _isConfirmingDisconnect;
        private set
        {
            if (SetProperty(ref _isConfirmingDisconnect, value))
            {
                OnPropertyChanged(nameof(IsMainInteractive));
                OnStateChanged();
            }
        }
    }

    public bool IsMainInteractive => !IsConfirmingDisconnect;

    /// <summary>Verdadeiro enquanto a sessão salva é verificada na abertura do aplicativo.</summary>
    public bool IsInitializing
    {
        get => _isInitializing;
        private set
        {
            if (SetProperty(ref _isInitializing, value))
            {
                OnStateChanged();
            }
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnStateChanged();
            }
        }
    }

    /// <summary>Verdadeiro enquanto o login aguarda a autorização no navegador.</summary>
    public bool IsSigningIn
    {
        get => _isSigningIn;
        private set
        {
            if (SetProperty(ref _isSigningIn, value))
            {
                OnStateChanged();
            }
        }
    }

    /// <summary>Verdadeiro enquanto os dados da conta são carregados (o ícone sobre a foto do perfil gira).</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                OnStateChanged();
            }
        }
    }

    public bool ShowLogin => !IsInitializing && !IsConnected;

    public bool ShowConnectButton => ShowLogin && !IsSigningIn && !IsLocalForm && !IsEmailForm;

    public UserProfile? Profile
    {
        get => _profile;
        private set
        {
            if (SetProperty(ref _profile, value))
            {
                OnPropertyChanged(nameof(HasProfile));
            }
        }
    }

    public bool HasProfile => Profile is not null;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Reutiliza a sessão salva, se houver, sem pedir login novamente.</summary>
    public async Task InitializeAsync()
    {
        try
        {
            if (_emailAccounts is not null && await _emailAccounts.HasSessionAsync())
            {
                // Conta com e-mail: o token da API está salvo, então entra direto.
                IsEmailSession = true;
                IsConnected = true;
                IsInitializing = false;
                await LoadConnectedDataAsync();
            }
            else if (await _session.HasSessionAsync())
            {
                IsConnected = true;
                IsInitializing = false;
                await LoadConnectedDataAsync();
            }
            else if (_localIdentity?.Load() is { SignedIn: true, Name: { } name })
            {
                // Usado sem conta da última vez: volta direto para as salas locais, sem depender da API.
                EnterLocalSession(name);
                IsInitializing = false;
                await LoadConnectedDataAsync();
            }
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
        finally
        {
            IsInitializing = false;
        }
    }

    private async Task ConnectAsync()
    {
        ErrorMessage = null;
        using var cancellation = new CancellationTokenSource();
        _signInCancellation = cancellation;
        IsSigningIn = true;

        try
        {
            await _session.SignInAsync(cancellation.Token);
            IsConnected = true;
        }
        catch (OperationCanceledException)
        {
            // Cancelado pelo usuário: volta à tela inicial sem mensagem de erro.
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
        finally
        {
            _signInCancellation = null;
            IsSigningIn = false;
        }

        if (IsConnected)
        {
            await LoadConnectedDataAsync();
        }
    }

    /// <summary>
    /// Clique na foto do perfil: traz o nome e a foto do Discord e os leva à API, para os outros verem. Amigos e grupos
    /// não entram aqui, porque já chegam sozinhos pelo hub. Se a API falhar, o perfil daqui já está certo.
    /// </summary>
    private async Task RefreshProfileAsync()
    {
        ErrorMessage = null;
        IsRefreshing = true;
        try
        {
            if (await LoadProfileAsync() && _profileSync is not null)
            {
                await _profileSync.SyncAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Falha ao levar o perfil à API central ({ExceptionType}).", ex.GetType().Name);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void StartLocal()
    {
        ErrorMessage = null;
        LocalName = _localIdentity?.Load().Name ?? "";
        IsLocalForm = true;
    }

    private async Task ConfirmLocalAsync()
    {
        if (_localIdentity is null || LocalIdentityStore.Clean(LocalName) is not { } name)
        {
            ErrorMessage = Strings.EnterLocalName;
            return;
        }

        ErrorMessage = null;
        _localIdentity.Save(_localIdentity.Load() with { Name = name, SignedIn = true });
        IsLocalForm = false;
        EnterLocalSession(name);
        await LoadConnectedDataAsync();
    }

    private void EnterLocalSession(string name)
    {
        _localRooms!.IsLocalOnly = true;
        _localRooms.SetIdentity(name);
        var avatar = AvatarUrlBuilder.Build(new DiscordUser { Id = "0" }, size: 128);
        Profile = new UserProfile(_localRooms.Me.Id.ToString(), name, name, null, avatar, HasCustomAvatar: false);
        IsLocalSession = true;
        IsConnected = true;
    }

    private async Task ConfirmDisconnectAsync()
    {
        IsConfirmingDisconnect = false;
        if (IsLocalSession)
        {
            await Groups.SignOutAsync();
            if (_localIdentity is not null)
            {
                _localIdentity.Save(_localIdentity.Load() with { SignedIn = false });
            }

            ResetToSignedOut();
            ErrorMessage = null;
            return;
        }

        // A conexão em tempo real fecha antes, e a sessão da API central é encerrada enquanto ainda há um token para identificá-la.
        await Groups.SignOutAsync();
        // Encerra a sessão na API (e, na conta com e-mail, apaga a sessão salva).
        await Friends.SignOutAsync();

        if (!IsEmailSession)
        {
            try
            {
                await _session.SignOutAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Falha ao encerrar a sessão ({ExceptionType}).", ex.GetType().Name);
            }
        }

        ResetToSignedOut();
        ErrorMessage = null;
    }

    private async Task LoadConnectedDataAsync()
    {
        ErrorMessage = null;
        IsRefreshing = true;
        try
        {
            if (IsLocalSession)
            {
                await Groups.LoadAsync();
                return;
            }

            await LoadProfileAsync();
            if (IsConnected)
            {
                await Task.WhenAll(Friends.LoadAsync(), Groups.LoadAsync());
            }
        }
        finally
        {
            IsRefreshing = false;
            DeliverPendingInvite();
        }
    }

    private async Task<bool> LoadProfileAsync()
    {
        _isLoadingProfile = true;
        try
        {
            Profile = IsEmailSession && _emailAccounts is not null
                ? await _emailAccounts.GetProfileAsync()
                : await _profileService.GetProfileAsync();
            // Nas salas locais, quem tem conta aparece com o nome e a foto do Discord.
            _localRooms?.SetIdentity(Profile.DisplayName, Profile.Id, Profile.AvatarHash);
            return true;
        }
        catch (Exception ex)
        {
            HandleError(ex);
            return false;
        }
        finally
        {
            _isLoadingProfile = false;
        }
    }

    /// <summary>O perfil falhou ao abrir (sem rede, por exemplo): a conexão de volta é a deixa para tentar de novo.</summary>
    private async Task RetryProfileAsync()
    {
        if (!IsConnected || IsLocalSession || Profile is not null || _isLoadingProfile)
        {
            return;
        }

        ErrorMessage = null;
        await LoadProfileAsync();
    }

    private void HandleError(Exception exception)
    {
        if (exception is DiscordException discord)
        {
            // Somente o tipo do erro vai para o log; mensagens e corpos de resposta ficam de fora.
            _logger.LogWarning("Operação falhou: {Kind} (HTTP {StatusCode}, trace {TraceId}).", discord.Kind, (int?)discord.StatusCode, discord.TraceId);
            if (discord.Kind == DiscordErrorKind.Unauthorized)
            {
                ResetToSignedOut();
            }
        }
        else
        {
            _logger.LogError(exception, "Erro inesperado.");
        }

        ErrorMessage = ErrorMessages.For(exception);
    }

    private void ResetToSignedOut()
    {
        Profile = null;
        IsLocalSession = false;
        IsEmailSession = false;
        if (_localRooms is not null)
        {
            _localRooms.IsLocalOnly = false;
        }

        _ = Groups.SignOutAsync();
        Friends.Clear();
        IsConfirmingDisconnect = false;
        IsConnected = false;
    }

    private void OnStateChanged()
    {
        OnPropertyChanged(nameof(ShowLogin));
        OnPropertyChanged(nameof(ShowConnectButton));
        OnPropertyChanged(nameof(ShowLocalLink));
        OnPropertyChanged(nameof(ShowEmailLink));
        StartLocalCommand.NotifyCanExecuteChanged();
        StartEmailCommand.NotifyCanExecuteChanged();
        ConnectCommand.NotifyCanExecuteChanged();
        CancelConnectCommand.NotifyCanExecuteChanged();
        RefreshProfileCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        ConfirmDisconnectCommand.NotifyCanExecuteChanged();
        CancelDisconnectCommand.NotifyCanExecuteChanged();
    }
}
