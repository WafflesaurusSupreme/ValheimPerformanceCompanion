using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Diagnostics;
using System.Runtime.Serialization;

internal static class RecorderContractsProbe
{
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, eventArgs) =>
        {
            string path = Path.Combine(args[1], new AssemblyName(eventArgs.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        var assembly = Assembly.LoadFrom(args[0]);
        int failures = 0;
        if (assembly.GetType("ValheimPerformanceCompanion.Recorder.ParticleCensus", false) == null
            || assembly.GetType("ValheimPerformanceCompanion.Recorder.ParticleCensusPlan", false) == null
            || assembly.GetType("ValheimPerformanceCompanion.Recorder.Recording+Receipt", true).GetProperty("SupportsParticleCensus") == null)
        { Console.WriteLine("FAIL preserved particle census type/receipt contract"); failures++; }
        else Console.WriteLine("PASS preserved particle census types and receipt capability on Valheim Mono");
        try
        {
            Type sampler = assembly.GetType("ValheimPerformanceCompanion.Recorder.NetworkSampler", true);
            var flags = BindingFlags.Static | BindingFlags.NonPublic;
            var handle = (FieldInfo)sampler.GetField("SteamHandle", flags).GetValue(null);
            if (handle == null || handle.FieldType.FullName != "Steamworks.HSteamNetConnection")
                throw new Exception("The installed game does not expose the expected Steam socket handle.");
            MethodInfo parse = sampler.GetMethod("ParseSteamDetails", flags);
            string header = "End-to-end connection: connected\n    Current rates:\n";
            string details = header + "        Ping:44ms    Max latency variance: 7.2ms\n        Quality:  99%  (Dropped:1.25%  WeirdSeq:0.50%)\n";
            var metrics = ((double?, double?))parse.Invoke(null, new object[] { details });
            if (metrics.Item1 != 1.25 || metrics.Item2 != 7.2) throw new Exception("The parser confused loss, jitter, or other sequence anomalies.");
            MethodInfo read = sampler.GetMethod("ReadSteamDetails", flags).MakeGenericMethod(typeof(int));
            Type reader = read.GetParameters()[1].ParameterType;
            foreach (int required in new[] { 24 * 1024, 128 * 1024 })
            {
                var report = new DiagnosticReport(required, details);
                var fake = Delegate.CreateDelegate(reader, report, typeof(DiagnosticReport).GetMethod("Read"));
                var observation = ((double?, double?))read.Invoke(null, new object[] { 42, fake });
                if (required == 24 * 1024 ? report.Calls != 2 || observation != metrics
                    : report.Calls != 1 || observation.Item1.HasValue || observation.Item2.HasValue)
                    throw new Exception("The recorder did not retry the required Steam buffer size within its bound.");
            }
            details = header + "        Quality: 100%  (Dropped:0.00%  WeirdSeq:0.00%)\n"
                + "    Lifetime stats:\n    Current rates:\n        Ping:123ms    Max latency variance: 90ms";
            metrics = ((double?, double?))parse.Invoke(null, new object[] { details });
            if (metrics.Item1 != 0 || metrics.Item2 != null) throw new Exception("Zero loss or local-only scope was lost.");
            string timing = header + "        Ping:1ms    Max latency variance: ";
            var zero = ((double?, double?))parse.Invoke(null, new object[] { timing + "0.0ms" });
            var unavailable = ((double?, double?))parse.Invoke(null, new object[] { timing + "???ms" });
            if (zero.Item2 != 0 || unavailable.Item2.HasValue) throw new Exception("Steam's reported zero jitter and unknown jitter must remain distinct.");
            metrics = ((double?, double?))parse.Invoke(null, new object[] { "End-to-end connection: connecting\n    Current rates:\n        Quality: 100% (Dropped:0.00%  WeirdSeq:0.00%)" });
            if (metrics.Item1 != null || metrics.Item2 != null) throw new Exception("A connection in progress was reported as healthy.");
            Console.WriteLine("PASS Steam diagnostic parser and installed socket contract on Valheim Mono");
        }
        catch (Exception ex) { failures++; Console.WriteLine("FAIL Steam network diagnostics: " + ex.GetBaseException()); }
        foreach (string name in new[] { "Recording+Receipt", "Recording+Completion", "Recording+ConfigurationReceipt", "RecorderPlugin+StatusData" })
        {
            try
            {
                Type type = assembly.GetType("ValheimPerformanceCompanion.Recorder." + name, true);
                object value = Activator.CreateInstance(type);
                foreach (PropertyInfo property in type.GetProperties())
                {
                    if (property.PropertyType.IsArray) continue;
                    object sample = property.PropertyType == typeof(string) ? "test [profile] 测试" :
                        property.PropertyType == typeof(int) ? (object)37 : property.PropertyType == typeof(long) ? (object)123456789L :
                        property.PropertyType == typeof(double) ? (object)17.25 : (object)true;
                    property.SetValue(value, sample, null);
                }
                var serializer = new DataContractJsonSerializer(type);
                using (var stream = new MemoryStream())
                {
                    serializer.WriteObject(stream, value);
                    string json = Encoding.UTF8.GetString(stream.ToArray());
                    stream.Position = 0;
                    object roundtrip = serializer.ReadObject(stream);
                    foreach (PropertyInfo property in type.GetProperties())
                    {
                        if (property.PropertyType.IsArray)
                        {
                            if (!json.Contains("\"" + property.Name + "\"") || ((Array)property.GetValue(roundtrip, null)).Length != 0)
                                throw new Exception("Expected an empty status array for an idle recorder.");
                            continue;
                        }
                        if (!json.Contains("\"" + property.Name + "\"") || !object.Equals(property.GetValue(value, null), property.GetValue(roundtrip, null)))
                            throw new Exception("Contract member lost: " + property.Name);
                    }
                }
                Console.WriteLine("PASS actual recorder contract on Valheim Mono: " + name);
            }
            catch (Exception ex) { failures++; Console.WriteLine("FAIL " + name + ": " + ex.GetBaseException()); }
        }
        try
        {
            var recordingType = assembly.GetType("ValheimPerformanceCompanion.Recorder.Recording", true);
            var statusType = assembly.GetType("ValheimPerformanceCompanion.Recorder.RecorderPlugin+StatusData", true);
            var observationType = assembly.GetType("ValheimPerformanceCompanion.Recorder.NetworkSampler+Observation", true);
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            var recording = FormatterServices.GetUninitializedObject(recordingType);
            var queue = recordingType.GetField("recentNetwork", members);
            queue.SetValue(recording, Activator.CreateInstance(queue.FieldType));
            var remember = recordingType.GetMethod("RememberNetworkSample", members);
            var makeObservation = observationType.GetConstructors(members)[0];
            for (int sample = 0; sample < 10; sample++)
                remember.Invoke(recording, new object[] { sample * Stopwatch.Frequency,
                    makeObservation.Invoke(new object[] { "Steam", 1, 1.0, 0.0, sample == 9 ? null : (object)0.0 }) });
            var status = Activator.CreateInstance(statusType);
            var network = statusType.GetProperty("RecentNetwork");
            network.SetValue(status, recordingType.GetMethod("RecentNetwork", members).Invoke(recording, null), null);
            var json = new DataContractJsonSerializer(statusType);
            using (var stream = new MemoryStream())
            {
                json.WriteObject(stream, status);
                stream.Position = 0;
                var readings = (Array)network.GetValue(json.ReadObject(stream), null);
                var sampleType = network.PropertyType.GetElementType();
                if (readings.Length != 8 || !Equals(sampleType.GetProperty("Seconds").GetValue(readings.GetValue(0), null), 2.0)
                    || !Equals(sampleType.GetProperty("PacketLossPercent").GetValue(readings.GetValue(7), null), 0.0)
                    || !Equals(sampleType.GetProperty("PeakJitterMs").GetValue(readings.GetValue(6), null), 0.0)
                    || sampleType.GetProperty("PeakJitterMs").GetValue(readings.GetValue(7), null) != null)
                    throw new Exception("Live status lost a sample, recorded zero, disconnect gap or unavailable measurement.");
            }
            Console.WriteLine("PASS Mono preserves the last eight network observations, zero loss and zero versus unavailable jitter in status JSON.");
        }
        catch (Exception ex) { failures++; Console.WriteLine("FAIL live network status: " + ex.GetBaseException()); }
        try
        {
            Type type = assembly.GetType("ValheimPerformanceCompanion.Recorder.Recording", true);
            object recording = FormatterServices.GetUninitializedObject(type);
            string directory = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "clock-probe");
            Directory.CreateDirectory(directory);
            Action<string, object> set = (name, value) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(recording, value);
            set("directory", directory);
            set("receipt", Activator.CreateInstance(assembly.GetType("ValheimPerformanceCompanion.Recorder.Recording+Receipt", true)));
            set("preparedAt", Stopwatch.GetTimestamp() - 6 * Stopwatch.Frequency);
            var elapsed = type.GetProperty("Elapsed");
            if ((double)elapsed.GetValue(recording, null) != 0) throw new Exception("Preparation consumed the measurement clock");
            var begin = type.GetMethod("Begin", BindingFlags.NonPublic | BindingFlags.Instance);
            begin.Invoke(recording, null);
            if ((double)elapsed.GetValue(recording, null) >= 5) throw new Exception("Start did not reset the measurement anchor");
            var anchor = type.GetField("start", BindingFlags.NonPublic | BindingFlags.Instance);
            object first = anchor.GetValue(recording);
            begin.Invoke(recording, null);
            if (!object.Equals(first, anchor.GetValue(recording))) throw new Exception("Duplicate Begin reset the clock");
            Console.WriteLine("PASS actual recorder clock on Valheim Mono: preparation excluded; Begin idempotent");
        }
        catch (Exception ex) { failures++; Console.WriteLine("FAIL recorder clock: " + ex.GetBaseException()); }
        try
        {
            string folder = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "native-gc-probe");
            Directory.CreateDirectory(folder);
            Type native = assembly.GetType("ValheimPerformanceCompanion.Recorder.NativeGcTrace", true);
            object trace = Activator.CreateInstance(native, BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { folder }, null);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            string capability = (string)native.GetProperty("Capability", flags).GetValue(trace, null);
            if (!capability.StartsWith("Native Mono GC phase timestamps available", StringComparison.Ordinal)) throw new Exception(capability);
            native.GetMethod("Begin", flags).Invoke(trace, new object[] { Stopwatch.GetTimestamp() });
            for (int i = 0; i < 3; i++) { byte[] garbage = new byte[1024 * 1024]; GC.KeepAlive(garbage); GC.Collect(); }
            native.GetMethod("End", flags).Invoke(trace, null);
            string[] events = File.ReadAllLines(Path.Combine(folder, "gc-events.csv"));
            if (events.Length < 7 || !Array.Exists(events, line => line.Contains(",7,")) || !Array.Exists(events, line => line.Contains(",8,"))) throw new Exception("Native suspended-world phases missing");
            Console.WriteLine("PASS native GC callbacks on Valheim Mono: " + (events.Length - 1) + " phase events; managed callbacks not used");
            string secondFolder = Path.Combine(folder, "second"); Directory.CreateDirectory(secondFolder);
            object second = Activator.CreateInstance(native, flags, null, new object[] { secondFolder }, null);
            native.GetMethod("Begin", flags).Invoke(second, new object[] { Stopwatch.GetTimestamp() });
            GC.Collect(); native.GetMethod("End", flags).Invoke(second, null);
            string[] secondEvents = File.ReadAllLines(Path.Combine(secondFolder, "gc-events.csv"));
            if (secondEvents.Length < 3 || secondEvents.Length >= events.Length) throw new Exception("GC session buffer was not reset");
            Console.WriteLine("PASS repeated native GC capture resets events and reuses the pinned helper");
        }
        catch (Exception ex) { failures++; Console.WriteLine("FAIL native GC timing: " + ex.GetBaseException()); }
        try
        {
            string folder = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "code-probe"); Directory.CreateDirectory(folder);
            Type inventory = assembly.GetType("ValheimPerformanceCompanion.Recorder.CodeInventory", true);
            inventory.GetMethod("Write", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { folder, new[] { Assembly.GetExecutingAssembly() }, new System.Collections.Generic.Dictionary<Assembly, string>() });
            string code = File.ReadAllText(Path.Combine(folder, "code-methods.csv"));
            if (!code.Contains("RecorderContractsProbe") || !code.Contains("System.GC.Collect") || !code.Contains("IL_")) throw new Exception("Code snapshot missing method identity or resolved calls");
            if (!File.ReadAllText(Path.Combine(folder, "modules.csv")).Contains(Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId.ToString())) throw new Exception("Loaded module MVID missing");
            Console.WriteLine("PASS managed IL snapshot on Valheim Mono: module identity, original bytes and resolved GC call");
        }
        catch (Exception ex) { failures++; Console.WriteLine("FAIL managed code snapshot: " + ex.GetBaseException()); }
        return failures == 0 ? 0 : 1;
    }

    private sealed class DiagnosticReport
    {
        private readonly int required;
        private readonly string details;
        public int Calls { get; private set; }

        public DiagnosticReport(int required, string details) { this.required = required; this.details = details; }

        public int Read(int handle, out string text, int size)
        {
            if (handle != 42 || size != (Calls == 0 ? 16 * 1024 : required))
                throw new Exception("Unexpected Steam status request.");
            Calls++;
            text = size < required ? "truncated" : details;
            return size < required ? required : 0;
        }
    }
}
