using ScreenCord.Contracts;
using ScreenCord.Infrastructure;
using ScreenCord.Localization;
using ScreenCord.Services;
using Microsoft.Extensions.Logging;

namespace ScreenCord.ViewModels;

/// <summary>Passo do formulário da conta com e-mail na tela inicial.</summary>
public enum EmailStep
{
    None,
    SignIn,
    Register,
    /// <summary>Digitar o código que confirma o e-mail (depois do cadastro, ou ao entrar sem ter confirmado).</summary>
    Verify,
    /// <summary>Pedir o código de recuperação da senha.</summary>
    Forgot,
    /// <summary>Digitar o código de recuperação e a senha nova.</summary>
    Reset,
}

/// <summary>Conta sem Discord: entrar, criar conta, confirmar o e-mail e recuperar a senha.</summary>
public sealed partial class MainViewModel
{
    private readonly IEmailAccountService? _emailAccounts;
    private EmailStep _emailStep;
    private bool _isEmailSession;
    private bool _isEmailBusy;
    private string _emailName = "";
    private string _emailUsername = "";
    private string _emailAddress = "";
    private string _emailLogin = "";
    private string _emailPassword = "";
    private string _emailCode = "";
    private string? _emailInfo;

    public bool CanUseEmail => _emailAccounts is not null;

    /// <summary>Conectado com uma conta com e-mail (sem Discord).</summary>
    public bool IsEmailSession
    {
        get => _isEmailSession;
        private set
        {
            if (SetProperty(ref _isEmailSession, value))
            {
                OnSessionKindChanged();
            }
        }
    }

    public bool ShowEmailLink => ShowConnectButton && CanUseEmail;

    public RelayCommand StartEmailCommand { get; }

    public RelayCommand ShowEmailSignInCommand { get; }

    public RelayCommand ShowEmailRegisterCommand { get; }

    public RelayCommand ShowEmailForgotCommand { get; }

    public RelayCommand CancelEmailCommand { get; }

    /// <summary>O botão principal do passo atual (entrar, criar conta, confirmar, enviar código, trocar a senha).</summary>
    public AsyncRelayCommand SubmitEmailCommand { get; }

    /// <summary>Manda outro código (de confirmação ou de recuperação, conforme o passo).</summary>
    public AsyncRelayCommand ResendEmailCodeCommand { get; }

    public EmailStep EmailStep
    {
        get => _emailStep;
        private set
        {
            if (SetProperty(ref _emailStep, value))
            {
                OnPropertyChanged(nameof(IsEmailForm));
                OnPropertyChanged(nameof(ShowLoginChoices));
                OnPropertyChanged(nameof(IsEmailSignIn));
                OnPropertyChanged(nameof(IsEmailRegister));
                OnPropertyChanged(nameof(IsEmailCodeStep));
                OnPropertyChanged(nameof(IsEmailForgot));
                OnPropertyChanged(nameof(IsEmailReset));
                OnPropertyChanged(nameof(ShowEmailLoginField));
                OnPropertyChanged(nameof(ShowEmailPasswordField));
                OnPropertyChanged(nameof(EmailTitle));
                OnPropertyChanged(nameof(EmailSubmitText));
                OnPropertyChanged(nameof(EmailPasswordPlaceholder));
                OnPropertyChanged(nameof(ShowConnectButton));
                OnPropertyChanged(nameof(ShowLocalLink));
                OnPropertyChanged(nameof(ShowEmailLink));
                StartLocalCommand.NotifyCanExecuteChanged();
                StartEmailCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsEmailForm => EmailStep != EmailStep.None;

    /// <summary>A área do "Conectar com Discord" (e da espera do navegador e do "sem conta"); some com o formulário de e-mail.</summary>
    public bool ShowLoginChoices => !IsEmailForm;

    public bool IsEmailSignIn => EmailStep == EmailStep.SignIn;

    public bool IsEmailRegister => EmailStep == EmailStep.Register;

    /// <summary>Passos com o campo do código (confirmação ou recuperação).</summary>
    public bool IsEmailCodeStep => EmailStep is EmailStep.Verify or EmailStep.Reset;

    public bool IsEmailForgot => EmailStep == EmailStep.Forgot;

    public bool IsEmailReset => EmailStep == EmailStep.Reset;

    /// <summary>E-mail ou nome de usuário: para entrar e para pedir a recuperação.</summary>
    public bool ShowEmailLoginField => EmailStep is EmailStep.SignIn or EmailStep.Forgot;

    /// <summary>Senha: ao entrar, ao criar a conta e (a nova) ao recuperar.</summary>
    public bool ShowEmailPasswordField => EmailStep is EmailStep.SignIn or EmailStep.Register or EmailStep.Reset;

    public string EmailTitle => EmailStep switch
    {
        EmailStep.Register => Strings.EmailRegisterTitle,
        EmailStep.Verify => Strings.EmailVerifyTitle,
        EmailStep.Forgot or EmailStep.Reset => Strings.EmailForgotTitle,
        _ => Strings.EmailSignInTitle,
    };

    public string EmailSubmitText => EmailStep switch
    {
        EmailStep.Register => Strings.EmailCreateAccount,
        EmailStep.Verify => Strings.EmailConfirm,
        EmailStep.Forgot => Strings.EmailSendCode,
        EmailStep.Reset => Strings.EmailChangePassword,
        _ => Strings.EmailSignIn,
    };

    public string EmailPasswordPlaceholder => EmailStep switch
    {
        EmailStep.Register => Strings.EmailCreatePasswordPlaceholder,
        EmailStep.Reset => Strings.EmailNewPasswordPlaceholder,
        _ => Strings.EmailPasswordPlaceholder,
    };

    public bool IsEmailBusy
    {
        get => _isEmailBusy;
        private set
        {
            if (SetProperty(ref _isEmailBusy, value))
            {
                SubmitEmailCommand.NotifyCanExecuteChanged();
                ResendEmailCodeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string EmailName
    {
        get => _emailName;
        set => SetProperty(ref _emailName, value ?? "");
    }

    public string EmailUsername
    {
        get => _emailUsername;
        set => SetProperty(ref _emailUsername, value ?? "");
    }

    /// <summary>E-mail do cadastro.</summary>
    public string EmailAddress
    {
        get => _emailAddress;
        set => SetProperty(ref _emailAddress, value ?? "");
    }

    /// <summary>E-mail ou nome de usuário (entrar, recuperar a senha). O código vai para a conta que ele identifica.</summary>
    public string EmailLogin
    {
        get => _emailLogin;
        set => SetProperty(ref _emailLogin, value ?? "");
    }

    /// <summary>A senha (ou a senha nova, na recuperação). Sai da memória ao trocar de passo e ao entrar.</summary>
    public string EmailPassword
    {
        get => _emailPassword;
        set => SetProperty(ref _emailPassword, value ?? "");
    }

    public string EmailCode
    {
        get => _emailCode;
        set => SetProperty(ref _emailCode, new string((value ?? "").Where(char.IsAsciiDigit).Take(EmailAccountRules.CodeLength).ToArray()));
    }

    /// <summary>Aviso do passo (ex.: para onde foi o código).</summary>
    public string? EmailInfo
    {
        get => _emailInfo;
        private set
        {
            if (SetProperty(ref _emailInfo, value))
            {
                OnPropertyChanged(nameof(HasEmailInfo));
            }
        }
    }

    public bool HasEmailInfo => !string.IsNullOrEmpty(EmailInfo);

    public static int MaxEmailNameLength => EmailAccountRules.MaxNameLength;

    public static int MaxEmailUsernameLength => EmailAccountRules.MaxUsernameLength + 1; // aceita um @ na frente, que a normalização tira

    public static int MaxEmailLength => EmailAccountRules.MaxEmailLength;

    public static int MaxEmailPasswordLength => EmailAccountRules.MaxPasswordLength;

    public static int EmailCodeLength => EmailAccountRules.CodeLength;

    private void OpenEmailStep(EmailStep step)
    {
        ErrorMessage = null;
        EmailInfo = null;
        EmailPassword = "";
        EmailCode = "";
        if (step == EmailStep.Forgot && EmailLogin.Length == 0 && EmailAddress.Length > 0)
        {
            EmailLogin = EmailAddress;
        }

        EmailStep = step;
    }

    private void CancelEmail()
    {
        ErrorMessage = null;
        EmailInfo = null;
        EmailPassword = "";
        EmailCode = "";
        EmailStep = EmailStep switch
        {
            // Do código ou da recuperação, volta para o "entrar"; dele, para a tela inicial.
            EmailStep.Verify or EmailStep.Forgot or EmailStep.Reset or EmailStep.Register => EmailStep.SignIn,
            _ => EmailStep.None,
        };
    }

    private async Task SubmitEmailAsync()
    {
        if (_emailAccounts is null || IsEmailBusy)
        {
            return;
        }

        if (ValidateEmailStep() is { } invalid)
        {
            ErrorMessage = invalid;
            return;
        }

        ErrorMessage = null;
        IsEmailBusy = true;
        try
        {
            switch (EmailStep)
            {
                case EmailStep.SignIn:
                    await _emailAccounts.SignInAsync(EmailLogin.Trim(), EmailPassword);
                    await EnterEmailSessionAsync();
                    break;

                case EmailStep.Register:
                    var sentTo = await _emailAccounts.RegisterAsync(EmailName.Trim(), EmailUsername.Trim(), EmailAddress.Trim(), EmailPassword);
                    EmailLogin = sentTo;
                    GoToCode(EmailStep.Verify, sentTo);
                    break;

                case EmailStep.Verify:
                    await _emailAccounts.VerifyAsync(EmailLogin.Trim(), EmailCode);
                    await EnterEmailSessionAsync();
                    break;

                case EmailStep.Forgot:
                    await _emailAccounts.ForgotPasswordAsync(EmailLogin.Trim());
                    GoToCode(EmailStep.Reset, EmailLogin.Trim());
                    break;

                case EmailStep.Reset:
                    await _emailAccounts.ResetPasswordAsync(EmailLogin.Trim(), EmailCode, EmailPassword);
                    await EnterEmailSessionAsync();
                    break;
            }
        }
        catch (DiscordException ex) when (ex.ErrorCode == EmailAccountService.NotVerified)
        {
            // Senha certa, e-mail sem confirmar: a API já mandou um código novo.
            GoToCode(EmailStep.Verify, EmailLogin.Trim());
        }
        catch (Exception ex)
        {
            if (ex is DiscordException discord)
            {
                _logger.LogWarning("Conta com e-mail: {Kind} ({ErrorCode}, HTTP {StatusCode}, trace {TraceId}).",
                    discord.Kind, discord.ErrorCode, (int?)discord.StatusCode, discord.TraceId);
            }
            else
            {
                _logger.LogError(ex, "Erro inesperado na conta com e-mail.");
            }

            ErrorMessage = EmailErrorMessage(ex);
        }
        finally
        {
            IsEmailBusy = false;
        }
    }

    private async Task ResendEmailCodeAsync()
    {
        if (_emailAccounts is null || IsEmailBusy || EmailLogin.Trim().Length == 0)
        {
            return;
        }

        ErrorMessage = null;
        IsEmailBusy = true;
        try
        {
            if (EmailStep == EmailStep.Reset)
            {
                await _emailAccounts.ForgotPasswordAsync(EmailLogin.Trim());
            }
            else
            {
                await _emailAccounts.ResendCodeAsync(EmailLogin.Trim());
            }

            EmailInfo = string.Format(Loc.Culture, Strings.EmailCodeResentFormat, EmailLogin.Trim());
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Falha ao reenviar o código ({ExceptionType}).", ex.GetType().Name);
            ErrorMessage = EmailErrorMessage(ex);
        }
        finally
        {
            IsEmailBusy = false;
        }
    }

    private void GoToCode(EmailStep step, string login)
    {
        EmailPassword = "";
        EmailCode = "";
        EmailStep = step;
        EmailInfo = string.Format(Loc.Culture, Strings.EmailCodeSentFormat, login);
    }

    private async Task EnterEmailSessionAsync()
    {
        EmailPassword = "";
        EmailCode = "";
        EmailInfo = null;
        EmailStep = EmailStep.None;
        IsEmailSession = true;
        IsConnected = true;
        await LoadConnectedDataAsync();
    }

    /// <summary>Confere o que dá para conferir antes de chamar a API (as mesmas regras dela); null se está tudo certo.</summary>
    private string? ValidateEmailStep() => EmailStep switch
    {
        EmailStep.SignIn when EmailLogin.Trim().Length == 0 || EmailPassword.Length == 0 => Strings.EmailFillAllFields,
        EmailStep.Register when EmailAccountRules.NormalizeName(EmailName) is null => Strings.EmailInvalidName,
        EmailStep.Register when EmailAccountRules.NormalizeUsername(EmailUsername) is null => Strings.EmailInvalidUsername,
        EmailStep.Register when EmailAccountRules.NormalizeEmail(EmailAddress) is null => Strings.EmailInvalidAddress,
        EmailStep.Register or EmailStep.Reset when !EmailAccountRules.IsValidPassword(EmailPassword) => Strings.EmailInvalidPassword,
        EmailStep.Verify or EmailStep.Reset when !EmailAccountRules.IsValidCode(EmailCode) => Strings.EmailInvalidCode,
        EmailStep.Forgot when EmailLogin.Trim().Length == 0 => Strings.EmailFillAllFields,
        _ => null,
    };

    /// <summary>O texto da API vem em português; aqui cada código vira o texto no idioma do aplicativo.</summary>
    private static string EmailErrorMessage(Exception exception) => (exception as DiscordException)?.ErrorCode switch
    {
        "invalid_credentials" => Strings.EmailWrongCredentials,
        "account_locked" => Strings.EmailAccountLocked,
        "invalid_code" => Strings.EmailInvalidCode,
        "email_taken" => Strings.EmailTaken,
        "username_taken" => Strings.EmailUsernameTaken,
        "invalid_name" => Strings.EmailInvalidName,
        "invalid_username" => Strings.EmailInvalidUsername,
        "invalid_email" => Strings.EmailInvalidAddress,
        "invalid_password" => Strings.EmailInvalidPassword,
        "email_unavailable" => Strings.EmailUnavailable,
        _ => ErrorMessages.For(exception),
    };
}
