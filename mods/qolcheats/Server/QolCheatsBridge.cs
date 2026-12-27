using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

internal sealed record QolCheatsClientConfig(bool CoinAllowCorrupted);

/// <summary>
/// Lightweight LECE NMOD v1 server-to-client bridge on channel <c>qolcheats</c>.
/// Pushes live client feature flags on area entry, on client handshake sync requests, and on mod reload/unload.
/// </summary>
internal sealed class QolCheatsBridge(string modId, Func<QolCheatsClientConfig> buildConfig)
{
    const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    const ushort EnvelopeVersion = 1;
    const string ConfigMessageType = "QolCheatsClientConfig";
    const string SyncRequestType = "QolCheatsSyncRequest";

    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    long _sequence;

    public void Register()
    {
        GameEvents.ClientReady.Add(modId, OnClientReady);
        GameEvents.PlayerEntered.Add(modId, OnPlayerEntered);
        Client.OnRuleset(modId, Client.DefaultRulesetId, OnRulesetMessage);
    }

    Task OnClientReady(Player player) => SendConfigSafe(player, buildConfig());

    Task OnPlayerEntered(Player player) => SendConfigSafe(player, buildConfig());

    async Task<bool> OnRulesetMessage(IClientChannel channel, ReadOnlyMemory<byte> payload)
    {
        if (!TryDecodeEnvelope(payload.Span, out string envChannel, out string envType))
            return false;
        if (!string.Equals(envChannel, modId, StringComparison.Ordinal))
            return false;
        if (!string.Equals(envType, SyncRequestType, StringComparison.Ordinal))
            return false;

        await SendConfigSafe(channel.Player, buildConfig());
        return true;
    }

    public void BroadcastToInGamePlayers() => Broadcast(buildConfig());

    public void BroadcastDisabledToInGamePlayers() => Broadcast(new QolCheatsClientConfig(CoinAllowCorrupted: false));

    void Broadcast(QolCheatsClientConfig config)
    {
        foreach (var player in Program.InGame.Keys)
        {
            if (player.Closed || player.LeavingArea) continue;
            _ = SendConfigSafe(player, config);
        }
    }

    async Task SendConfigSafe(Player player, QolCheatsClientConfig config)
    {
        if (player.Closed || player.LeavingArea) return;
        try
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            long seq = Interlocked.Increment(ref _sequence);
            byte[] envelope = EncodeEnvelope(modId, ConfigMessageType, json, seq);
            await Client.For(player).SendRuleset(Client.DefaultRulesetId, envelope,
                $"qolcheats config (coinAllowCorrupted={config.CoinAllowCorrupted})");
        }
        catch { }
    }

    internal static byte[] EncodeEnvelope(string channel, string messageType, string json, long sequence)
    {
        int chLen = Utf8.GetByteCount(channel);
        int typeLen = Utf8.GetByteCount(messageType);
        int bodyLen = Utf8.GetByteCount(json);
        byte[] bytes = new byte[checked(22 + chLen + typeLen + bodyLen)];
        Span<byte> frame = bytes;
        BinaryPrimitives.WriteUInt32BigEndian(frame, EnvelopeMagic);
        BinaryPrimitives.WriteUInt16BigEndian(frame[4..], EnvelopeVersion);
        BinaryPrimitives.WriteUInt16BigEndian(frame[6..], checked((ushort)chLen));
        Utf8.GetBytes(channel, frame[8..]);
        BinaryPrimitives.WriteUInt16BigEndian(frame[(8 + chLen)..], checked((ushort)typeLen));
        Utf8.GetBytes(messageType, frame[(10 + chLen)..]);
        BinaryPrimitives.WriteInt32BigEndian(frame[(10 + chLen + typeLen)..], bodyLen);
        Utf8.GetBytes(json, frame[(14 + chLen + typeLen)..]);
        BinaryPrimitives.WriteInt64BigEndian(frame[^8..], sequence);
        return bytes;
    }

    internal static bool TryDecodeEnvelope(ReadOnlySpan<byte> frame, out string channel, out string messageType)
    {
        channel = "";
        messageType = "";
        if (frame.Length < 22
            || BinaryPrimitives.ReadUInt32BigEndian(frame) != EnvelopeMagic
            || BinaryPrimitives.ReadUInt16BigEndian(frame[4..]) != EnvelopeVersion)
            return false;

        int chLen = BinaryPrimitives.ReadUInt16BigEndian(frame[6..]);
        if (chLen == 0 || chLen > frame.Length - 22) return false;
        int typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame[(8 + chLen)..]);
        if (typeLen == 0 || typeLen > frame.Length - 22 - chLen) return false;
        int bodyLen = BinaryPrimitives.ReadInt32BigEndian(frame[(10 + chLen + typeLen)..]);
        if (bodyLen != frame.Length - 22 - chLen - typeLen) return false;

        try
        {
            channel = Utf8.GetString(frame.Slice(8, chLen));
            messageType = Utf8.GetString(frame.Slice(10 + chLen, typeLen));
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
