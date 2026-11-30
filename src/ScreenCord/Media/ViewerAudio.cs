using Microsoft.Extensions.Logging;

namespace ScreenCord.Media;

/// <summary>Saída de áudio de quem assiste (o <see cref="AudioPlayer"/>; nos testes, uma falsa).</summary>
internal interface IAudioOutput : IDisposable
{
    float Volume { get; set; }

    bool IsMuted { get; set; }

    void Enqueue(ReadOnlySpan<byte> opus);
}

/// <summary>
/// Áudio de uma transmissão assistida. A saída só é aberta no primeiro pacote de áudio: quem compartilha pode ligar
/// o áudio no meio da transmissão (trocando as configurações), e quem já assistia passa a ouvir sem reconectar.
/// Volume e mudo valem desde já e são aplicados quando a saída abrir.
/// </summary>
internal sealed class ViewerAudio : IDisposable
{
    private readonly Func<IAudioOutput> _create;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private IAudioOutput? _output;
    private float _volume = 1;
    private bool _muted;
    private bool _failed;
    private bool _disposed;

    public ViewerAudio(Func<IAudioOutput> create, ILogger logger)
    {
        _create = create;
        _logger = logger;
    }

    /// <summary>Já chegou áudio e a saída abriu.</summary>
    public bool IsPlaying
    {
        get
        {
            lock (_lock)
            {
                return _output is not null;
            }
        }
    }

    /// <summary>A saída de áudio do computador não abriu: o áudio desta transmissão não toca.</summary>
    public bool HasFailed
    {
        get
        {
            lock (_lock)
            {
                return _failed;
            }
        }
    }

    public float Volume
    {
        get
        {
            lock (_lock)
            {
                return _volume;
            }
        }
        set
        {
            lock (_lock)
            {
                _volume = value;
                if (_output is not null)
                {
                    _output.Volume = value;
                }
            }
        }
    }

    public bool IsMuted
    {
        get
        {
            lock (_lock)
            {
                return _muted;
            }
        }
        set
        {
            lock (_lock)
            {
                _muted = value;
                if (_output is not null)
                {
                    _output.IsMuted = value;
                }
            }
        }
    }

    public void Enqueue(ReadOnlySpan<byte> opus)
    {
        IAudioOutput? output;
        lock (_lock)
        {
            if (_disposed || _failed)
            {
                return;
            }

            if (_output is null)
            {
                try
                {
                    _output = _create();
                    _output.Volume = _volume;
                    _output.IsMuted = _muted;
                }
                catch (Exception ex)
                {
                    _output?.Dispose();
                    _output = null;
                    _failed = true;
                    _logger.LogWarning("Saída de áudio indisponível ({ExceptionType}).", ex.GetType().Name);
                    return;
                }
            }

            output = _output;
        }

        // Fora da trava: a saída se protege contra o descarte no meio do caminho.
        output.Enqueue(opus);
    }

    public void Dispose()
    {
        IAudioOutput? output;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            output = _output;
            _output = null;
        }

        output?.Dispose();
    }
}
