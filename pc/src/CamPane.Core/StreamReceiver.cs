// 映像の受け手: StreamConfig の検査(§9.2)、StreamConfig の前と次のキーフレームまでの VideoFrame を捨てる、SPS の書き足し、復号、
// RequestKeyframe の間引き(1 秒に 1 回。FR-7)、10 秒に 3 回の復号エラーで Notice(stop)(§10)、1 秒ごとの Stats。OS は呼ばない。
// OnFrameAsync は受信の 1 本の流れから呼ぶ。UI からは MarkShown・RequestKeyframeAsync・StopAsync、1 秒ごとに SendStatsAsync を呼ぶ。
namespace CamPane.Core;

/// <summary>復号した 1 枚(NV12)。nv12 は呼び出しの間だけ有効。</summary>
public delegate void DecodedPicture(ReadOnlySpan<byte> nv12, FrameLayout layout);

/// <summary>受け手から画面へ渡す 1 枚。timing は表示の時に MarkShown へ返す。</summary>
public delegate void PictureSink(ReadOnlySpan<byte> nv12, FrameLayout layout, PictureTiming timing);

/// <summary>その絵の VideoFrame の seq と、端末の時計の captureUs・sendUs。</summary>
public readonly record struct PictureTiming(uint Seq, long CaptureUs, long SendUs);

/// <summary>H.264 のデコーダー(PC 側は Media Foundation、テストは偽物)。</summary>
public interface IVideoDecoder : IDisposable
{
    /// <summary>1 アクセスユニット(Annex B)を入れ、出せる絵を全部 onPicture に渡す。復号できなければ VideoDecoderException。</summary>
    void Decode(ReadOnlySpan<byte> accessUnit, long timestampUs, DecodedPicture onPicture);
}

public sealed class VideoDecoderException : Exception
{
    public VideoDecoderException()
    {
    }

    public VideoDecoderException(string message) : base(message)
    {
    }

    public VideoDecoderException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>1 秒の数字。Shown・Decoded・Dropped・DecoderErrors はその 1 秒の数。FirstPictureAfter は今の StreamConfig から最初の絵が出るまでに入れた VideoFrame の数。</summary>
public sealed record ReceiverSecond(int Shown, int Decoded, int Dropped, int DecoderErrors, long TotalDecoded, int? FirstPictureAfter,
    LatencySummary DecodeLatency, LatencySummary ShownLatency, int Width, int Height);

public sealed class StreamReceiver : IDisposable
{
    public const long KeyframeIntervalUs = 1_000_000;
    public const long ErrorWindowUs = 10_000_000;
    public const int ErrorsToStop = 3;

    private readonly Func<MessageType, byte[], CancellationToken, ValueTask> _send;
    private readonly Func<IVideoDecoder> _createDecoder;
    private readonly IClock _clock;
    private readonly Func<long?> _clockOffsetUs;
    private readonly Action<string> _log;
    private readonly Lock _lock = new();
    private readonly Queue<long> _errorTimes = new();
    private readonly Queue<PictureTiming> _pending = new();
    private readonly LatencyStats _decodeLatency = new();
    private readonly LatencyStats _shownLatency = new();
    private IVideoDecoder? _decoder;
    private StreamConfigMsg? _config;
    private byte[] _parameterSets = [];
    private bool _needKeyframe = true;
    private uint? _expectedSeq;
    private long? _lastKeyframeRequestUs;
    private int _framesSinceConfig;
    private int? _firstPictureAfter;
    private int _shown, _decoded, _dropped, _errors;
    private long _totalDecoded;

    /// <param name="send">枠を 1 つ送る(LinkSession.SendAsync)。</param>
    /// <param name="clockOffsetUs">端末の時計 − PC の時計(LinkSession.Latency.OffsetUs)。まだ分からなければ null。</param>
    public StreamReceiver(Func<MessageType, byte[], CancellationToken, ValueTask> send, Func<IVideoDecoder> createDecoder, IClock clock,
        Func<long?> clockOffsetUs, Action<string> log)
    {
        _send = send;
        _createDecoder = createDecoder;
        _clock = clock;
        _clockOffsetUs = clockOffsetUs;
        _log = log;
    }

    /// <summary>復号した絵の行き先(画面)。受信の流れのスレッドから、受け手の lock の中で呼ばれる。</summary>
    public PictureSink? Sink { get; set; }

    /// <summary>正しい StreamConfig を受けた(D-6: 最初の 1 回で映像のウィンドウを開く)。</summary>
    public event Action<StreamConfigMsg>? ConfigReceived;

    /// <summary>10 秒に 3 回の復号エラーで Notice(stop) を送った(窓に「映像を表示できません」)。</summary>
    public event Action? DecodeFailed;

    /// <summary>今の StreamConfig。受ける前・止めた後は null。</summary>
    public StreamConfigMsg? Config
    {
        get
        {
            lock (_lock)
            {
                return _config;
            }
        }
    }

    /// <summary>StreamConfig の値が §9.2 の範囲にあり、sps・pps が Base64 で読めるか。読めた sps・pps を返す。</summary>
    public static bool TryValidate(StreamConfigMsg c, out byte[] sps, out byte[] pps)
    {
        sps = pps = [];
        if (c.Width is < 16 or > 4096 || c.Height is < 16 or > 4096 || c.Fps is < 1 or > 60 || c.RotationDegrees is not (0 or 90 or 180 or 270))
        {
            return false;
        }

        var s = DecodeBase64(c.Sps);
        var p = DecodeBase64(c.Pps);
        if (s is not { Length: > 0 } || p is not { Length: > 0 })
        {
            return false;
        }

        (sps, pps) = (s, p);
        return true;
    }

    /// <summary>端末から来た映像の枠を 1 つ扱う。接続を閉じるべきなら Bye の reason を返す(StreamConfig が範囲の外・読めない = decoder)。</summary>
    public async ValueTask<string?> OnFrameAsync(Frame frame, CancellationToken ct)
    {
        switch ((MessageType)frame.Type)
        {
            case MessageType.StreamConfig:
                return OnConfig(frame.Payload.Span);
            case MessageType.VideoFrame:
                var (requestKeyframe, stop) = OnVideo(frame.Payload);
                if (stop)
                {
                    await _send(MessageType.Notice, Messages.StopNotice(), ct).ConfigureAwait(false);
                    _log("復号のエラーが 10 秒に 3 回続いたので、Notice(stop) を送った");
                    DecodeFailed?.Invoke();
                }
                else if (requestKeyframe)
                {
                    await RequestKeyframeAsync(ct).ConfigureAwait(false);
                }

                return null;
            default:
                return null; // 受け手の扱う枠ではない(Link が先に分ける)
        }
    }

    private string? OnConfig(ReadOnlySpan<byte> payload)
    {
        StreamConfigMsg config;
        byte[] sps, pps;
        try
        {
            config = Messages.FromJson<StreamConfigMsg>(payload);
        }
        catch (FormatException ex)
        {
            _log($"StreamConfig を読めないので閉じる: {ex.Message}");
            return Reasons.Decoder;
        }

        if (!TryValidate(config, out sps, out pps))
        {
            _log($"StreamConfig が範囲の外なので閉じる({config.Width}x{config.Height}、{config.Fps} fps、回転 {config.RotationDegrees})");
            return Reasons.Decoder;
        }

        var (rewritten, note) = RewriteSps(sps);
        lock (_lock)
        {
            ResetDecoder();
            _config = config;
            _parameterSets = [0, 0, 0, 1, .. rewritten, 0, 0, 0, 1, .. pps];
            _expectedSeq = null;
            _errorTimes.Clear();
            _framesSinceConfig = 0;
            _firstPictureAfter = null;
        }

        _log($"StreamConfig: {config.Width}x{config.Height}、{config.Fps} fps、{config.Profile}、{config.Camera}、回転 {config.RotationDegrees}。SPS: {note}");
        ConfigReceived?.Invoke(config);
        return null;
    }

    private (bool RequestKeyframe, bool Stop) OnVideo(ReadOnlyMemory<byte> payload)
    {
        lock (_lock)
        {
            if (_config is null)
            {
                _dropped++; // StreamConfig の前(§9.2)・止めた後
                return (false, false);
            }

            VideoFrameMsg v;
            try
            {
                v = Messages.ParseVideoFrame(payload);
            }
            catch (FormatException ex)
            {
                _dropped++;
                _log($"VideoFrame を読めないので捨てた: {ex.Message}");
                return (false, false);
            }

            var request = false;
            if (_expectedSeq is { } expected && v.Seq != expected)
            {
                // 受信の待ち(256 件)か端末の送信の詰まりで、途中のフレームが抜けた。次のキーフレームから描き直す
                _log($"seq が飛んだ({expected} を待っていて {v.Seq} が来た)。キーフレームまで捨てる");
                ResetDecoder();
                request = true;
            }

            _expectedSeq = v.Seq + 1;
            if (_needKeyframe && !v.Key)
            {
                _dropped++;
                return (true, false);
            }

            _needKeyframe = false;
            var data = v.Key ? RewriteInBand(v.Data) : v.Data;
            _framesSinceConfig++;
            try
            {
                if (_decoder is null)
                {
                    _decoder = _createDecoder();
                    _decoder.Decode(_parameterSets, v.CaptureUs, OnPicture);
                }

                _pending.Enqueue(new PictureTiming(v.Seq, v.CaptureUs, v.SendUs));
                _decoder.Decode(data.Span, v.CaptureUs, OnPicture);
                return (request, false);
            }
            catch (VideoDecoderException ex)
            {
                // §10: デコーダーを作り直し、RequestKeyframe を送る。10 秒に 3 回続けば Notice(stop)
                _errors++;
                _log($"復号のエラー: {ex.Message}");
                ResetDecoder();
                var now = _clock.NowUs;
                _errorTimes.Enqueue(now);
                while (_errorTimes.Count > 0 && now - _errorTimes.Peek() >= ErrorWindowUs)
                {
                    _errorTimes.Dequeue();
                }

                if (_errorTimes.Count >= ErrorsToStop)
                {
                    _config = null;
                    return (false, true);
                }

                return (true, false);
            }
        }
    }

    // _lock の中で、デコーダーの Decode から呼ばれる
    private void OnPicture(ReadOnlySpan<byte> nv12, FrameLayout layout)
    {
        var timing = _pending.TryDequeue(out var t) ? t : default;
        _decoded++;
        _totalDecoded++;
        _firstPictureAfter ??= _framesSinceConfig;
        if (_clockOffsetUs() is { } offset)
        {
            _decodeLatency.Add(_clock.NowUs + offset - timing.SendUs);
        }

        Sink?.Invoke(nv12, layout, timing);
    }

    private void ResetDecoder()
    {
        _decoder?.Dispose();
        _decoder = null;
        _pending.Clear();
        _needKeyframe = true;
    }

    /// <summary>画面に出した(表示の時に呼ぶ)。「送信から表示まで」(FR-11)を測る。</summary>
    public void MarkShown(PictureTiming timing)
    {
        Interlocked.Increment(ref _shown);
        if (_clockOffsetUs() is { } offset)
        {
            _shownLatency.Add(_clock.NowUs + offset - timing.SendUs);
        }
    }

    /// <summary>RequestKeyframe を送る。1 秒に 1 回まで(FR-7)で、間引いたら false。映していなければ送らない。</summary>
    public async ValueTask<bool> RequestKeyframeAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            var now = _clock.NowUs;
            if (_config is null || (_lastKeyframeRequestUs is { } last && now - last < KeyframeIntervalUs))
            {
                return false;
            }

            _lastKeyframeRequestUs = now;
        }

        await _send(MessageType.RequestKeyframe, [], ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>映すのを止める(窓を閉じた・Esc・トレイ。D-5): Notice(stop) を送り、次の StreamConfig まで映像を捨てる。</summary>
    public async ValueTask StopAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            _config = null;
            ResetDecoder();
        }

        await _send(MessageType.Notice, Messages.StopNotice(), ct).ConfigureAwait(false);
    }

    /// <summary>この 1 秒の数字を取り、数え直す。1 秒ごとに 1 か所からだけ呼ぶ。</summary>
    public ReceiverSecond TakeSecond()
    {
        lock (_lock)
        {
            var second = new ReceiverSecond(Interlocked.Exchange(ref _shown, 0), _decoded, _dropped, _errors, _totalDecoded, _firstPictureAfter,
                _decodeLatency.TakeSecond(), _shownLatency.TakeSecond(), _config?.Width ?? 0, _config?.Height ?? 0);
            _decoded = _dropped = _errors = 0;
            return second;
        }
    }

    /// <summary>この 1 秒の数字を取り、Stats(shown・dropped・decoderErrors)を端末へ送る(§9.2)。</summary>
    public async ValueTask<ReceiverSecond> SendStatsAsync(CancellationToken ct)
    {
        var s = TakeSecond();
        await _send(MessageType.Stats, Messages.ToJson(new StatsMsg(s.Shown, s.Dropped, s.DecoderErrors)), ct).ConfigureAwait(false);
        return s;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _decoder?.Dispose();
            _decoder = null;
        }
    }

    /// <summary>キーフレームの頭の SPS を書き足す(並べ替えなし。契約「分かっている実物」)。SPS が無ければそのまま。</summary>
    private ReadOnlyMemory<byte> RewriteInBand(ReadOnlyMemory<byte> data)
    {
        var nals = AnnexB.Split(data.Span, out _);
        if (!nals.Exists(n => n.Type == 7))
        {
            return data;
        }

        return Sps.RewriteStream(data.ToArray(), nals).Data;
    }

    private static (byte[] Sps, string Note) RewriteSps(byte[] sps)
    {
        try
        {
            var (nal, note) = Sps.AddReorderLimit(sps);
            return (nal ?? sps, note);
        }
        catch (InvalidDataException ex)
        {
            return (sps, $"読めないので書き換えない: {ex.Message}");
        }
    }

    private static byte[]? DecodeBase64(string text)
    {
        var buffer = new byte[text.Length];
        return Convert.TryFromBase64String(text, buffer, out var written) ? buffer[..written] : null;
    }
}
