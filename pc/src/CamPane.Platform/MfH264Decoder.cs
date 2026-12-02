// Media Foundation の H.264 デコーダー(同期の MFT だけ。低遅延の設定)に 1 アクセスユニットずつ入れ、出せる NV12 の絵を全部取り出す(押し込み型)。
// 非同期の MFT(ハードウェア)と D3D のマネージャーは使わない。手順は Learn の Basic MFT Processing Model / Handling Stream Changes / H.264 Video Decoder。
// CamPane の Probe(Phase 0)の H264Decoder.cs から写し、ファイルを読む形を「1 枚ずつ入れる」形に変えた。失敗は VideoDecoderException にする。
using System.Runtime.InteropServices;
using CamPane.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Variant;

namespace CamPane.Platform;

public sealed unsafe class MfH264Decoder : IVideoDecoder
{
    private const int MaxCandidates = 8;
    private const int MaxOutputTypes = 64;
    private const int MaxStreamChanges = 8;
    private const int MaxNotAccepting = 16;
    private const int MaxOutputsPerInput = 64;
    private const int MaxFrameBytes = 64 * 1024 * 1024;

    private readonly Action<string> _log;
    private IMFTransform* _mft;
    private IMFSample* _ownSample; // 自分で確保した出力のサンプル。MFT が確保する型なら null のまま
    private bool _mftAllocates;
    private bool _started;
    private int _streamChanges;
    private FrameLayout _layout;
    private byte[] _nv12 = [];

    private MfH264Decoder(Action<string> log)
    {
        _log = log;
        Mf.Check(PInvoke.MFStartup(PInvoke.MF_VERSION, PInvoke.MFSTARTUP_FULL), "MFStartup");
        _started = true;
        try
        {
            Open();
            Send(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING);
            Send(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>使っているデコーダーの名前と CLSID。</summary>
    public string Name { get; private set; } = "";

    /// <summary>デコーダーを作る。作れなければ VideoDecoderException。log には失敗した呼び出しだけを書く(映像の中身は書かない)。</summary>
    public static MfH264Decoder Create(Action<string> log)
    {
        try
        {
            return new MfH264Decoder(log);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            throw new VideoDecoderException($"H.264 のデコーダーを作れない: {ex.Message}", ex);
        }
    }

    public void Decode(ReadOnlySpan<byte> accessUnit, long timestampUs, DecodedPicture onPicture)
    {
        ObjectDisposedException.ThrowIf(_mft == null, this);
        try
        {
            var sample = MakeSample(accessUnit, timestampUs * 10);
            try
            {
                for (var refused = 0; ; refused++)
                {
                    var hr = _mft->ProcessInput(0, sample, 0);
                    if (hr != HRESULT.MF_E_NOTACCEPTING)
                    {
                        Mf.Check(hr, "IMFTransform::ProcessInput");
                        break;
                    }

                    // 出力が溜まっている合図。出力を引いてから、同じサンプルを入れ直す
                    if (refused >= MaxNotAccepting)
                    {
                        throw new InvalidOperationException($"IMFTransform::ProcessInput が MF_E_NOTACCEPTING を {MaxNotAccepting} 回続けて返した");
                    }

                    Drain(onPicture);
                }
            }
            finally
            {
                sample->Release();
            }

            Drain(onPicture);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            throw new VideoDecoderException(ex.Message, ex);
        }
    }

    // NEED_MORE_INPUT が返るまで出力を引く。形式の変更(STREAM_CHANGE)は決め直して続ける。
    private void Drain(DecodedPicture onPicture)
    {
        for (var i = 0; i < MaxOutputsPerInput + MaxStreamChanges; i++)
        {
            var output = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = 0, pSample = _mftAllocates ? null : _ownSample };
            uint status = 0;
            var hr = _mft->ProcessOutput(0, 1, &output, &status);
            if (output.pEvents != null)
            {
                output.pEvents->Release();
            }

            try
            {
                if (hr.Succeeded)
                {
                    if ((output.dwStatus & (uint)_MFT_OUTPUT_DATA_BUFFER_FLAGS.MFT_OUTPUT_DATA_BUFFER_NO_SAMPLE) == 0 && output.pSample != null)
                    {
                        var length = CopyFrame(output.pSample);
                        onPicture(_nv12.AsSpan(0, length), _layout);
                    }

                    continue;
                }
            }
            finally
            {
                if (_mftAllocates && output.pSample != null)
                {
                    output.pSample->Release();
                }
            }

            if (hr == HRESULT.MF_E_TRANSFORM_NEED_MORE_INPUT)
            {
                return;
            }

            if (hr == HRESULT.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                if (++_streamChanges > MaxStreamChanges)
                {
                    throw new InvalidOperationException($"MF_E_TRANSFORM_STREAM_CHANGE が {MaxStreamChanges} 回を超えた");
                }

                NegotiateOutput(afterStreamChange: true);
                continue;
            }

            Mf.Check(hr, "IMFTransform::ProcessOutput");
        }

        throw new InvalidOperationException($"1 回の入力に {MaxOutputsPerInput} 枚を超える出力が来た");
    }

    public void Dispose()
    {
        ReleaseOwnSample();
        if (_mft != null)
        {
            _mft->Release();
            _mft = null;
        }

        if (_started)
        {
            _started = false;
            _ = PInvoke.MFShutdown();
        }
    }

    private void Send(MFT_MESSAGE_TYPE message)
    {
        var hr = _mft->ProcessMessage(message, 0);
        if (hr.Failed)
        {
            _log($"IMFTransform::ProcessMessage({message}) が失敗: {Mf.Describe(hr)}(続ける)");
        }
    }

    // 同期の MFT の候補を列挙の順に試し、入力(H264)と出力(NV12)が決まった最初の 1 つを使う。
    private void Open()
    {
        using var list = Mf.EnumH264Decoders(MFT_ENUM_FLAG.MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER);
        var reasons = new List<string>();
        for (var i = 0; i < Math.Min(list.Count, MaxCandidates); i++)
        {
            Name = Mf.Label(list[i]);
            try
            {
                var iid = IMFTransform.IID_Guid;
                IMFTransform* mft = null;
                Mf.Check(list[i]->ActivateObject(&iid, (void**)&mft), "IMFActivate::ActivateObject(IMFTransform)");
                _mft = mft;
                RefuseAsync();
                ApplyLowLatency();
                SetInputType();
                NegotiateOutput(afterStreamChange: false);
                return;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                reasons.Add($"{Name}: {ex.Message}");
                ReleaseOwnSample();
                if (_mft != null)
                {
                    _mft->Release();
                    _mft = null;
                }
            }
        }

        throw new InvalidOperationException($"同期の H.264 デコーダーの候補 {list.Count} 個のうち、使える物が無かった({string.Join(" / ", reasons)})");
    }

    // Learn: MF_TRANSFORM_ASYNC が 0 でなければ非同期。GetAttributes か GetUINT32 が失敗するなら同期。
    private void RefuseAsync()
    {
        IMFAttributes* attributes = null;
        if (_mft->GetAttributes(&attributes).Failed || attributes == null)
        {
            return;
        }

        try
        {
            if (attributes->GetUINT32(PInvoke.MF_TRANSFORM_ASYNC, out uint isAsync).Succeeded && isAsync != 0)
            {
                throw new InvalidOperationException("非同期の MFT だった(同期の呼び方しかしない)");
            }
        }
        finally
        {
            attributes->Release();
        }
    }

    // 型を決める前に低遅延を頼む(CODECAPI_AVLowLatencyMode と MF_LOW_LATENCY は同じ GUID)。Probe の (b)〜(d) で効いた。失敗はログだけ。
    private void ApplyLowLatency()
    {
        var key = typeof(CODECAPI_AVLowLatencyMode).GUID;
        ICodecAPI* codec = null;
        IMFAttributes* attributes = null;
        try
        {
            var iid = ICodecAPI.IID_Guid;
            if (_mft->QueryInterface(&iid, (void**)&codec).Succeeded)
            {
                var value = default(VARIANT);
                value.vt = VARENUM.VT_UI4;
                value.ulVal = 1;
                var hr = codec->SetValue(key, value);
                if (hr.Failed)
                {
                    _log($"ICodecAPI::SetValue(低遅延) が失敗: {Mf.Describe(hr)}");
                }
            }
            else
            {
                codec = null;
            }

            if (_mft->GetAttributes(&attributes).Succeeded && attributes != null)
            {
                var hr = attributes->SetUINT32(PInvoke.MF_LOW_LATENCY, 1);
                if (hr.Failed)
                {
                    _log($"IMFAttributes::SetUINT32(MF_LOW_LATENCY) が失敗: {Mf.Describe(hr)}");
                }
            }
            else
            {
                attributes = null;
            }
        }
        finally
        {
            if (codec != null)
            {
                codec->Release();
            }

            if (attributes != null)
            {
                attributes->Release();
            }
        }
    }

    // 入力の type は major type と subtype の 2 つだけでよく、大きさは後で MF_E_TRANSFORM_STREAM_CHANGE で知らされる。
    // subtype は H264_ES でなく H264(1 サンプル = 1 枚)。H264_ES では次のサンプルが来るまで絵の終わりが分からず、いつも 1 枚遅れた(2026-11-25 の PlatformTests)。
    private void SetInputType()
    {
        IMFMediaType* type = null;
        Mf.Check(PInvoke.MFCreateMediaType(&type), "MFCreateMediaType");
        try
        {
            Mf.Check(type->SetGUID(PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Video), "IMFMediaType::SetGUID(MF_MT_MAJOR_TYPE)");
            Mf.Check(type->SetGUID(PInvoke.MF_MT_SUBTYPE, PInvoke.MFVideoFormat_H264), "IMFMediaType::SetGUID(MF_MT_SUBTYPE)");
            Mf.Check(_mft->SetInputType(0, type, 0), "IMFTransform::SetInputType(MFVideoFormat_H264)");
        }
        finally
        {
            type->Release();
        }
    }

    // デコーダーが出せる形式から NV12 を探して決める。最初の 1 回は仮の形式で、絵の大きさは STREAM_CHANGE の後に決まる。
    private void NegotiateOutput(bool afterStreamChange)
    {
        for (uint index = 0; index < MaxOutputTypes; index++)
        {
            IMFMediaType* type = null;
            var hr = _mft->GetOutputAvailableType(0, index, &type);
            if (hr == HRESULT.MF_E_NO_MORE_TYPES)
            {
                break;
            }

            Mf.Check(hr, $"IMFTransform::GetOutputAvailableType(0, {index})");
            try
            {
                Mf.Check(type->GetGUID(PInvoke.MF_MT_SUBTYPE, out Guid subtype), "IMFMediaType::GetGUID(MF_MT_SUBTYPE)");
                if (subtype != PInvoke.MFVideoFormat_NV12)
                {
                    continue;
                }

                Mf.Check(_mft->SetOutputType(0, type, 0), "IMFTransform::SetOutputType(MFVideoFormat_NV12)");
                _layout = ReadLayout(type, required: afterStreamChange);
                PrepareOutputSample();
                return;
            }
            finally
            {
                type->Release();
            }
        }

        throw new InvalidOperationException("デコーダーが出せる形式に NV12 が無かった");
    }

    // ストライドは MF_MT_DEFAULT_STRIDE、無ければ MFGetStrideForBitmapInfoHeader。仮の形式(required = false)では読めなくても止めない。
    private static FrameLayout ReadLayout(IMFMediaType* type, bool required)
    {
        FrameLayout Fail(string why) => required ? throw new InvalidOperationException(why) : default;

        if (type->GetUINT64(PInvoke.MF_MT_FRAME_SIZE, out ulong size).Failed)
        {
            return Fail("IMFMediaType::GetUINT64(MF_MT_FRAME_SIZE) が失敗");
        }

        var width = (int)(size >> 32); // 上位 32 ビットが幅、下位 32 ビットが高さ
        var height = (int)(size & 0xFFFF_FFFF);
        if (width is < 16 or > 4096 || height is < 16 or > 4096)
        {
            return Fail($"絵の大きさ {width}x{height} は 16〜4096 の外");
        }

        int stride;
        if (type->GetUINT32(PInvoke.MF_MT_DEFAULT_STRIDE, out uint rawStride).Succeeded)
        {
            stride = (int)rawStride; // UINT32 で入っているが、符号つきとして読む
        }
        else
        {
            var fourCc = BitConverter.ToUInt32(PInvoke.MFVideoFormat_NV12.ToByteArray(), 0);
            if (PInvoke.MFGetStrideForBitmapInfoHeader(fourCc, (uint)width, out stride).Failed)
            {
                return Fail($"MFGetStrideForBitmapInfoHeader(NV12, {width}) が失敗");
            }
        }

        if (stride < width)
        {
            return Fail($"ストライド {stride} が幅 {width} より小さい");
        }

        var key = PInvoke.MF_MT_MINIMUM_DISPLAY_APERTURE;
        MFVideoArea area = default;
        if (type->GetBlob(&key, (byte*)&area, (uint)sizeof(MFVideoArea), null).Succeeded
            && area.OffsetX.value >= 0 && area.OffsetY.value >= 0 && area.Area.cx > 0 && area.Area.cy > 0
            && area.OffsetX.value + area.Area.cx <= width && area.OffsetY.value + area.Area.cy <= height)
        {
            return new FrameLayout(width, height, stride, area.OffsetX.value, area.OffsetY.value, area.Area.cx, area.Area.cy);
        }

        return new FrameLayout(width, height, stride, 0, 0, width, height);
    }

    // PROVIDES_SAMPLES なら MFT がサンプルを確保する。それ以外は、こちらが cbSize 以上のバッファを渡す。
    private void PrepareOutputSample()
    {
        Mf.Check(_mft->GetOutputStreamInfo(0, out MFT_OUTPUT_STREAM_INFO info), "IMFTransform::GetOutputStreamInfo");
        ReleaseOwnSample();
        _mftAllocates = (info.dwFlags & (uint)_MFT_OUTPUT_STREAM_INFO_FLAGS.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0;
        if (_mftAllocates)
        {
            return;
        }

        var size = Math.Max(Math.Max(info.cbSize, (uint)_layout.MinLength), 1u);
        if (size > MaxFrameBytes)
        {
            throw new InvalidOperationException($"出力のバッファの大きさ {size} バイトが上限 {MaxFrameBytes} を超えた");
        }

        IMFMediaBuffer* buffer = null;
        IMFSample* sample = null;
        try
        {
            // そろえる単位は「単位 - 1」で渡す(16 バイトなら 0x0F)
            Mf.Check(
                info.cbAlignment > 1
                    ? PInvoke.MFCreateAlignedMemoryBuffer(size, info.cbAlignment - 1, &buffer)
                    : PInvoke.MFCreateMemoryBuffer(size, &buffer),
                $"MFCreateMemoryBuffer({size})");
            Mf.Check(PInvoke.MFCreateSample(&sample), "MFCreateSample");
            Mf.Check(sample->AddBuffer(buffer), "IMFSample::AddBuffer");
            _ownSample = sample;
            sample = null;
        }
        finally
        {
            if (sample != null)
            {
                sample->Release();
            }

            if (buffer != null)
            {
                buffer->Release();
            }
        }
    }

    // 1 アクセスユニットを、開始コードつきのまま 1 つのサンプルに包む(Probe の (c)(d): 1 枚ずつ入れると溜めが減る)。
    private static IMFSample* MakeSample(ReadOnlySpan<byte> data, long time100ns)
    {
        IMFMediaBuffer* buffer = null;
        IMFSample* sample = null;
        try
        {
            Mf.Check(PInvoke.MFCreateMemoryBuffer((uint)Math.Max(data.Length, 1), &buffer), $"MFCreateMemoryBuffer({data.Length})");
            Mf.Check(buffer->Lock(out byte* destination, out uint capacity, out _), "IMFMediaBuffer::Lock(入力)");
            try
            {
                data.CopyTo(new Span<byte>(destination, checked((int)capacity)));
            }
            finally
            {
                Mf.Check(buffer->Unlock(), "IMFMediaBuffer::Unlock(入力)");
            }

            Mf.Check(buffer->SetCurrentLength((uint)data.Length), "IMFMediaBuffer::SetCurrentLength");
            Mf.Check(PInvoke.MFCreateSample(&sample), "MFCreateSample");
            Mf.Check(sample->AddBuffer(buffer), "IMFSample::AddBuffer");
            Mf.Check(sample->SetSampleTime(time100ns), "IMFSample::SetSampleTime");
            var result = sample;
            sample = null;
            return result;
        }
        finally
        {
            if (sample != null)
            {
                sample->Release();
            }

            if (buffer != null)
            {
                buffer->Release();
            }
        }
    }

    // 出力のバッファを、長さを確かめてから配列に写す。Lock で得る並びは、余白のない最小のストライド(MF_MT_DEFAULT_STRIDE)。
    private int CopyFrame(IMFSample* sample)
    {
        IMFMediaBuffer* buffer = null;
        Mf.Check(sample->ConvertToContiguousBuffer(&buffer), "IMFSample::ConvertToContiguousBuffer");
        try
        {
            int length;
            Mf.Check(buffer->Lock(out byte* source, out _, out uint current), "IMFMediaBuffer::Lock(出力)");
            try
            {
                if (_layout.MinLength == 0 || current < _layout.MinLength || current > MaxFrameBytes)
                {
                    throw new InvalidOperationException($"出力のバッファの長さ {current} バイトが見込み {_layout.MinLength} と合わない");
                }

                length = (int)current;
                if (_nv12.Length < length)
                {
                    _nv12 = new byte[length];
                }

                new ReadOnlySpan<byte>(source, length).CopyTo(_nv12);
            }
            finally
            {
                Mf.Check(buffer->Unlock(), "IMFMediaBuffer::Unlock(出力)");
            }

            if (!_mftAllocates)
            {
                Mf.Check(buffer->SetCurrentLength(0), "IMFMediaBuffer::SetCurrentLength(0)"); // 同じバッファを次の 1 枚にも使う
            }

            return length;
        }
        finally
        {
            buffer->Release();
        }
    }

    private void ReleaseOwnSample()
    {
        if (_ownSample != null)
        {
            _ownSample->Release();
            _ownSample = null;
        }
    }
}
