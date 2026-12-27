using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Addresses;
using LocalExile.Client.Sdk.Raw;

namespace QolCheats.Client;

/// <summary>
/// Client Feature 1: allows the 3.29 client's <c>add_built_in_support</c> currency action (Coin of Power / Skill /
/// Knowledge) to target already-corrupted gems when enabled.
/// <para>
/// Installs a single Pre-hook on <c>FUN_141f85210</c> (RVA <c>0x1F85210</c>, identical in 3.29.3c and 3.29.3d;
/// verified against its exact 32-byte position-independent prologue).
/// </para>
/// </summary>
internal sealed class CoinCorruptedGateFeature : IQolCheatsClientFeature
{
    public const ulong AllowCorruptedHelperRva = 0x1F85210UL;
    public const string AllowCorruptedHelperPrologue =
        "40534883ec20488b01488bd9488b10488b42408078100075404c8b5a384883c2";

    const int NodeKeyOffset = 0x20;
    const int NodeKeyLengthOffset = 0x30;
    const int NodeKeyCapacityOffset = 0x38;
    const ulong TargetActionChars = 20; // "add_built_in_support".Length
    static readonly byte[] TargetActionUtf16 = Encoding.Unicode.GetBytes("add_built_in_support");

    readonly object _gate = new();
    IRawMemory? _raw;
    Action<string>? _info;
    IDisposable? _hook;
    volatile bool _allowCorrupted = true;
    volatile bool _disposed;
    bool _installed;

    public void Install(IClientContext context)
    {
        if (context.Addresses.Build is not (ClientBuildId.Build3293c or ClientBuildId.Build3293d)
            || context.Addresses.ImageBase == nint.Zero)
        {
            context.Logger.Warn(
                $"QoL Cheats corrupted-coin gate skipped on unsupported build '{context.Addresses.BuildVersion}' ({context.Addresses.Build}).");
            return;
        }

        nint targetAddr = unchecked((nint)((ulong)context.Addresses.ImageBase + AllowCorruptedHelperRva));
        IRawMemory raw = context.Raw;

        lock (_gate)
        {
            _raw = raw;
            _info = context.Logger.Info;
        }

        var hook = raw.InstallHookChain(targetAddr, AllowCorruptedHelperPrologue, HookPhase.Pre, OnAllowCorruptedPre);
        lock (_gate)
        {
            _hook = hook;
            _installed = true;
        }
        context.Logger.Info(
            $"QoL Cheats corrupted-coin gate installed on '{context.Addresses.BuildVersion}' ({context.Addresses.Build}).");
    }

    public void ApplyConfig(QolCheatsClientConfig config)
    {
        _allowCorrupted = config.CoinAllowCorrupted;
    }

    void OnAllowCorruptedPre(HookContext ctx)
    {
        if (_disposed || !_allowCorrupted) return;
        var raw = _raw;
        if (raw is null || ctx.Args.Length == 0) return;

        // FUN_141f85210(rcx = &local_80): *rcx = &nodePtr, **rcx = rb-tree nodePtr.
        nint param1 = unchecked((nint)ctx.Args[0]);
        if (param1 == nint.Zero) return;
        if (!raw.TryRead<nint>(param1, out nint ppNode) || ppNode == nint.Zero) return;
        if (!raw.TryRead<nint>(ppNode, out nint node) || node == nint.Zero) return;

        // MSVC std::wstring at node + 0x20: [0x00..0x0F] SSO/ptr, [0x10] _Mysize, [0x18] _Myres.
        if (!raw.TryRead<ulong>(node + NodeKeyLengthOffset, out ulong charLen) || charLen != TargetActionChars)
            return;
        if (!raw.TryRead<ulong>(node + NodeKeyCapacityOffset, out ulong capacity))
            return;

        nint strPtr;
        if (capacity > 7)
        {
            if (!raw.TryRead<nint>(node + NodeKeyOffset, out strPtr) || strPtr == nint.Zero)
                return;
        }
        else
        {
            strPtr = node + NodeKeyOffset;
        }

        byte[] bytes;
        try { bytes = raw.ReadBytes(strPtr, TargetActionUtf16.Length); }
        catch { return; }

        if (bytes.Length == TargetActionUtf16.Length
            && bytes.AsSpan().SequenceEqual(TargetActionUtf16))
        {
            ctx.SkipOriginal = true;
            ctx.ReturnValue = 1;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Interlocked.Exchange(ref _hook, null)?.Dispose();
        bool wasInstalled;
        Action<string>? info;
        lock (_gate)
        {
            wasInstalled = _installed;
            _installed = false;
            info = _info;
            _info = null;
            _raw = null;
        }
        if (wasInstalled) info?.Invoke("QoL Cheats corrupted-coin gate removed.");
    }
}
