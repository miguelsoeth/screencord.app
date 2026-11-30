using Microsoft.Extensions.Logging.Abstractions;
using ScreenCord.Media;

namespace ScreenCord.Tests;

public class ViewerAudioTests
{
    private sealed class FakeOutput : IAudioOutput
    {
        public float Volume { get; set; } = 1;

        public bool IsMuted { get; set; }

        public int Packets { get; private set; }

        public bool Disposed { get; private set; }

        public void Enqueue(ReadOnlySpan<byte> opus) => Packets++;

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void SemPacoteDeAudio_NaoAbreASaida()
    {
        var created = 0;
        using var audio = new ViewerAudio(() => { created++; return new FakeOutput(); }, NullLogger.Instance);

        audio.Volume = 0.4f;
        audio.IsMuted = true;

        Assert.Equal(0, created);
        Assert.False(audio.IsPlaying);
    }

    [Fact]
    public void AudioLigadoNoMeio_AbreNoPrimeiroPacoteComVolumeEMudoJaEscolhidos()
    {
        // Quem assiste entrou numa transmissão sem áudio e ajustou o volume; depois quem compartilha ligou o áudio.
        var outputs = new List<FakeOutput>();
        using var audio = new ViewerAudio(() => { var o = new FakeOutput(); outputs.Add(o); return o; }, NullLogger.Instance);
        audio.Volume = 0.4f;
        audio.IsMuted = true;

        audio.Enqueue([1, 2, 3]);
        audio.Enqueue([4, 5, 6]);

        var output = Assert.Single(outputs);
        Assert.Equal(2, output.Packets);
        Assert.Equal(0.4f, output.Volume);
        Assert.True(output.IsMuted);
        Assert.True(audio.IsPlaying);

        audio.Volume = 0.8f;
        audio.IsMuted = false;
        Assert.Equal(0.8f, output.Volume);
        Assert.False(output.IsMuted);
    }

    [Fact]
    public void SaidaIndisponivel_NaoTentaDeNovoACadaPacote()
    {
        var attempts = 0;
        using var audio = new ViewerAudio(() => { attempts++; throw new InvalidOperationException("sem dispositivo"); }, NullLogger.Instance);

        audio.Enqueue([1]);
        audio.Enqueue([2]);

        Assert.Equal(1, attempts);
        Assert.True(audio.HasFailed);
        Assert.False(audio.IsPlaying);
    }

    [Fact]
    public void DepoisDoDescarte_FechaASaidaEIgnoraPacotes()
    {
        var outputs = new List<FakeOutput>();
        var audio = new ViewerAudio(() => { var o = new FakeOutput(); outputs.Add(o); return o; }, NullLogger.Instance);
        audio.Enqueue([1]);

        audio.Dispose();
        audio.Enqueue([2]);

        var output = Assert.Single(outputs);
        Assert.True(output.Disposed);
        Assert.Equal(1, output.Packets);
    }
}
