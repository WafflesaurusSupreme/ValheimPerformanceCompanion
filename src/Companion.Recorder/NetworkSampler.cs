using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using Steamworks;

namespace ValheimPerformanceCompanion.Recorder;

internal sealed class NetworkSampler
{
    private readonly ManualLogSource logger;
    private long nextSample;
    private ZSteamSocket? previousSocket;
    private HSteamNetConnection previousHandle = HSteamNetConnection.Invalid;
    private int connection;
    private bool warned;

    internal NetworkSampler(ManualLogSource logger) => this.logger = logger;

    internal readonly struct Observation
    {
        internal Observation(string source, int connection, double? ping = null, double? loss = null, double? jitter = null)
        { Source = source; Connection = connection; Ping = ping; Loss = loss; Jitter = jitter; }
        internal string Source { get; }
        internal int Connection { get; }
        internal double? Ping { get; }
        internal double? Loss { get; }
        internal double? Jitter { get; }
    }

    internal Observation? Sample(long stamp)
    {
        if (stamp < nextSample) return null;
        nextSample = stamp + Stopwatch.Frequency;
        string source = "Unavailable";
        try
        {
            ZNet? net = ZNet.instance;
            ISocket? socket = net != null ? net.GetServerPeer()?.m_socket : null;
            if (socket == null || !socket.IsConnected()) return Gap("Offline");
            if (socket is not ZSteamSocket steam) return Gap(source);
            source = "Steam";
            return ReadSteam(steam);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TypeLoadException or MissingMemberException
            or FileNotFoundException or FileLoadException or DllNotFoundException or EntryPointNotFoundException)
        {
            if (!warned)
            {
                logger.LogWarning("Performance Companion network statistics unavailable (" + ex.GetType().Name + ").");
                warned = true;
            }
            return Gap(source);
        }
    }

    private Observation Gap(string source)
    {
        previousSocket = null;
        previousHandle = HSteamNetConnection.Invalid;
        return new Observation(source, 0);
    }

    private static readonly FieldInfo? SteamHandle = typeof(ZSteamSocket).GetField("m_con",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private Observation ReadSteam(ZSteamSocket socket)
    {
        if (SteamHandle?.GetValue(socket) is not HSteamNetConnection handle || handle == HSteamNetConnection.Invalid)
            return Gap("Steam");
        SteamNetConnectionRealTimeStatus_t status = default;
        SteamNetConnectionRealTimeLaneStatus_t lanes = default;
        if (SteamNetworkingSockets.GetConnectionRealTimeStatus(handle, ref status, 0, ref lanes) != EResult.k_EResultOK
            || status.m_eState != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected)
            return Gap("Steam");

        if (!ReferenceEquals(socket, previousSocket) || handle != previousHandle)
        {
            previousSocket = socket;
            previousHandle = handle;
            connection++;
        }
        double? ping = status.m_nPing >= 0 ? status.m_nPing : null;
        // The structured Steam quality includes sequence anomalies. The diagnostic's
        // local end-to-end section exposes dropped packets and peak jitter separately.
        var details = ReadSteamDetails(handle, SteamNetworkingSockets.GetDetailedConnectionStatus);
        return new Observation("Steam", connection, ping, details.Loss, details.Jitter);
    }

    internal delegate int ConnectionDetails<T>(T handle, out string text, int size);

    internal static (double? Loss, double? Jitter) ReadSteamDetails<T>(T handle, ConnectionDetails<T> read)
    {
        const int initialSize = 16 * 1024, maximumSize = 64 * 1024;
        int result = read(handle, out string text, initialSize);
        if (result > initialSize && result <= maximumSize)
            result = read(handle, out text, result);
        return result == 0 ? ParseSteamDetails(text) : default;
    }

    private static readonly Regex SteamLoss = new Regex(@"^Quality:[^\r\n(]*\(Dropped:\s*(\d+(?:\.\d+)?)%", RegexOptions.CultureInvariant);
    private static readonly Regex SteamJitter = new Regex(@"^Ping:.*?Max latency variance:\s*(\d+(?:\.\d+)?)ms", RegexOptions.CultureInvariant);

    internal static (double? Loss, double? Jitter) ParseSteamDetails(string? text)
    {
        if (string.IsNullOrEmpty(text)) return default;
        using var reader = new StringReader(text);
        bool endToEnd = false, current = false;
        double? loss = null, jitter = null;
        while (reader.ReadLine() is string line)
        {
            line = line.Trim();
            if (!endToEnd)
            {
                endToEnd = line == "End-to-end connection: connected";
                continue;
            }
            if (line.StartsWith("Lifetime stats", StringComparison.Ordinal)
                || line.StartsWith("Stats received", StringComparison.Ordinal)
                || line.StartsWith("Router", StringComparison.Ordinal)
                || line.StartsWith("Relay", StringComparison.Ordinal)
                || line.StartsWith("End-to-end connection:", StringComparison.Ordinal))
                break;
            if (line == "Current rates:")
            {
                if (current) break;
                current = true;
            }
            if (!current) continue;
            loss ??= ReadValue(SteamLoss, line, 100);
            jitter ??= ReadValue(SteamJitter, line, int.MaxValue);
            if (loss.HasValue && jitter.HasValue) break;
        }
        return (loss, jitter);
    }

    private static double? ReadValue(Regex pattern, string line, double maximum) =>
        double.TryParse(pattern.Match(line).Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
        && value <= maximum ? value : null;

}
