using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace ScreenCord.Views;

/// <summary>
/// O <see cref="PasswordBox"/> não deixa ligar a senha (de propósito, para ela não ficar numa propriedade). Aqui ela vai
/// e volta pelo <c>Password</c> anexado, e <c>HasPassword</c> mostra o texto de apoio do estilo quando a caixa está vazia.
/// O ViewModel limpa a senha ao trocar de passo e ao entrar, e a caixa acompanha.
/// </summary>
public static class PasswordBoxAssist
{
    public static readonly DependencyProperty PasswordProperty = DependencyProperty.RegisterAttached(
        "Password", typeof(string), typeof(PasswordBoxAssist),
        // Padrão null (não ""): o primeiro valor do binding, mesmo vazio, é uma mudança, e é nela que a caixa se liga.
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnPasswordChanged));

    private static readonly DependencyPropertyKey HasPasswordKey = DependencyProperty.RegisterAttachedReadOnly(
        "HasPassword", typeof(bool), typeof(PasswordBoxAssist), new PropertyMetadata(false));

    public static readonly DependencyProperty HasPasswordProperty = HasPasswordKey.DependencyProperty;

    // Liga o PasswordChanged uma vez por caixa.
    private static readonly DependencyProperty AttachedProperty = DependencyProperty.RegisterAttached(
        "Attached", typeof(bool), typeof(PasswordBoxAssist), new PropertyMetadata(false));

    public static string GetPassword(DependencyObject element) => element.GetValue(PasswordProperty) as string ?? "";

    public static void SetPassword(DependencyObject element, string value) => element.SetValue(PasswordProperty, value);

    public static bool GetHasPassword(DependencyObject element) => (bool)element.GetValue(HasPasswordProperty);

    /// <summary>
    /// Senha à mostra (o olhinho do estilo <c>PasswordInput</c>): o modelo troca os pontos por um TextBox ligado ao
    /// mesmo <c>Password</c>. O foco vai junto, com o cursor no fim, para continuar digitando.
    /// </summary>
    public static readonly DependencyProperty IsRevealedProperty = DependencyProperty.RegisterAttached(
        "IsRevealed", typeof(bool), typeof(PasswordBoxAssist), new PropertyMetadata(false, OnIsRevealedChanged));

    public static bool GetIsRevealed(DependencyObject element) => (bool)element.GetValue(IsRevealedProperty);

    public static void SetIsRevealed(DependencyObject element, bool value) => element.SetValue(IsRevealedProperty, value);

    private static void OnIsRevealedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        WireTemplate(box);

        // Depois do trigger do modelo trocar a visibilidade.
        box.Dispatcher.BeginInvoke(() =>
        {
            if (e.NewValue is true && box.Template?.FindName("RevealedText", box) is TextBox text)
            {
                text.Focus();
                text.CaretIndex = text.Text.Length;
            }
            else if (e.NewValue is false && box.IsVisible)
            {
                box.Focus();
            }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        if (!(bool)box.GetValue(AttachedProperty))
        {
            box.SetValue(AttachedProperty, true);
            box.PasswordChanged += OnBoxPasswordChanged;
            box.Loaded += (_, _) => WireTemplate(box);
            WireTemplate(box);
        }

        var value = e.NewValue as string ?? "";
        if (box.Password != value)
        {
            box.Password = value;
        }

        box.SetValue(HasPasswordKey, value.Length > 0);
    }

    /// <summary>
    /// Liga o texto à mostra (<c>RevealedText</c>) ao <see cref="PasswordProperty"/> e o olhinho (<c>RevealButton</c>) ao
    /// <see cref="IsRevealedProperty"/>, se o modelo os tiver. Em código porque, no dicionário do tema, o caminho
    /// <c>(views:PasswordBoxAssist.Password)</c> de um binding não se resolve (PathError).
    /// </summary>
    internal static void WireTemplate(PasswordBox box)
    {
        if (box.Template is not { } template)
        {
            return;
        }

        if (template.FindName("RevealedText", box) is TextBox text && BindingOperations.GetBinding(text, TextBox.TextProperty) is null)
        {
            BindingOperations.SetBinding(text, TextBox.TextProperty, new Binding
            {
                Path = new PropertyPath(PasswordProperty),
                Source = box,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            });
        }

        if (template.FindName("RevealButton", box) is ToggleButton toggle && BindingOperations.GetBinding(toggle, ToggleButton.IsCheckedProperty) is null)
        {
            BindingOperations.SetBinding(toggle, ToggleButton.IsCheckedProperty, new Binding
            {
                Path = new PropertyPath(IsRevealedProperty),
                Source = box,
                Mode = BindingMode.TwoWay,
            });
        }
    }

    private static void OnBoxPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.SetValue(HasPasswordKey, box.Password.Length > 0);
        if (GetPassword(box) != box.Password)
        {
            box.SetCurrentValue(PasswordProperty, box.Password);
        }
    }
}
