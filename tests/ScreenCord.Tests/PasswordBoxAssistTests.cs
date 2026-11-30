using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;
using ScreenCord.Views;

namespace ScreenCord.Tests;

public class PasswordBoxAssistTests
{
    private sealed class Source : INotifyPropertyChanged
    {
        private string _password = "";

        public string Password
        {
            get => _password;
            set
            {
                _password = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Password)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    private static void DoEvents() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

    private static (PasswordBox Box, Source Source) Bound(string initial)
    {
        var source = new Source { Password = initial };
        var box = new PasswordBox();
        BindingOperations.SetBinding(box, PasswordBoxAssist.PasswordProperty,
            new Binding(nameof(Source.Password)) { Source = source, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        return (box, source);
    }

    [Fact]
    public void ComecandoVazia_DigitarEsconde_OTextoDeApoio_EChegaAoViewModel()
    {
        // O ViewModel começa com "" (igual ao vazio): a caixa precisa se ligar mesmo assim.
        RunSta(() =>
        {
            var (box, source) = Bound("");
            Assert.False(PasswordBoxAssist.GetHasPassword(box));

            box.Password = "senha-boa-123";

            Assert.True(PasswordBoxAssist.GetHasPassword(box));
            Assert.Equal("senha-boa-123", source.Password);
        });
    }

    [Fact]
    public void Olhinho_MostraASenha_EOQueSeDigitaAliChegaAoViewModel()
    {
        RunSta(() =>
        {
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack; // registra o esquema pack:// fora de um Application
            var theme = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/ScreenCord;component/Themes/Dark.xaml", UriKind.Relative));
            var (box, source) = Bound("");
            box.Style = (System.Windows.Style)theme["PasswordInput"];
            Assert.True(box.ApplyTemplate());
            box.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.LoadedEvent)); // liga o modelo
            box.Password = "abc";

            var text = (TextBox)box.Template.FindName("RevealedText", box);
            var dots = (System.Windows.FrameworkElement)box.Template.FindName("PART_ContentHost", box);
            var eye = (System.Windows.Controls.Primitives.ToggleButton)box.Template.FindName("RevealButton", box);
            Assert.Equal(System.Windows.Visibility.Collapsed, text.Visibility);

            eye.IsChecked = true; // o clique no olhinho
            DoEvents();
            Assert.True(PasswordBoxAssist.GetIsRevealed(box));
            Assert.Equal(System.Windows.Visibility.Visible, text.Visibility);
            Assert.Equal(System.Windows.Visibility.Hidden, dots.Visibility);
            Assert.Equal("abc", text.Text);

            text.Text = "abcdef";
            Assert.Equal("abcdef", source.Password);
            Assert.Equal("abcdef", box.Password);

            eye.IsChecked = false;
            Assert.False(PasswordBoxAssist.GetIsRevealed(box));
            Assert.Equal(System.Windows.Visibility.Collapsed, text.Visibility);
            Assert.Equal("abcdef", box.Password);
        });
    }

    [Fact]
    public void ViewModelLimpa_ACaixaEsvazia_EOTextoDeApoioVolta()
    {
        RunSta(() =>
        {
            var (box, source) = Bound("");
            box.Password = "abc";

            source.Password = "";

            Assert.Equal("", box.Password);
            Assert.False(PasswordBoxAssist.GetHasPassword(box));

            // E continua ligada depois de limpar.
            box.Password = "outra";
            Assert.Equal("outra", source.Password);
        });
    }
}
