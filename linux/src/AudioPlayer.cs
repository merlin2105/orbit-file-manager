using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit;

/// <summary>
/// Plays audio files through a headless mpv process (JSON IPC over a unix socket) so the window can
/// show a small player bar: title, cover, play/pause, next track in the folder, time and a seek slider.
/// </summary>
public static class AudioPlayer
{
    public sealed record State(bool Active, string Path, double Position, double Duration, bool Paused);

    static Process mpv;
    static string socketPath;
    static StreamWriter writer;
    static readonly Dictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    static int nextId = 1;
    static readonly object gate = new();

    public static bool Available => IconService.Which("mpv") != null;

    static AudioPlayer()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
    }

    public static void Shutdown()
    {
        try { if (mpv != null && !mpv.HasExited) mpv.Kill(true); } catch { }
    }

    static bool EnsureStarted()
    {
        lock (gate)
        {
            if (mpv is { HasExited: false } && writer != null) return true;
            var exe = IconService.Which("mpv");
            if (exe == null) return false;
            try
            {
                socketPath = Path.Combine(Path.GetTempPath(), $"orbit-mpv-{Environment.ProcessId}-{Guid.NewGuid():N}.sock");
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = false,
                };
                foreach (var a in new[]
                         {
                             "--no-video", "--audio-display=no", "--idle=yes", "--force-window=no",
                             "--no-terminal", "--no-input-terminal", "--really-quiet", "--keep-open=no",
                             "--prefetch-playlist=yes", $"--input-ipc-server={socketPath}"
                         })
                    psi.ArgumentList.Add(a);
                mpv = Process.Start(psi);
                if (mpv == null) return false;
                mpv.Exited += (_, _) => { lock (gate) { writer = null; } FailAll(); };
                mpv.ErrorDataReceived += (_, _) => { };
                mpv.OutputDataReceived += (_, _) => { };
                mpv.BeginErrorReadLine();
                mpv.BeginOutputReadLine();

                for (int i = 0; i < 150 && !File.Exists(socketPath); i++) Thread.Sleep(30);
                if (!File.Exists(socketPath)) return false;

                var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                sock.Connect(new UnixDomainSocketEndPoint(socketPath));
                var stream = new NetworkStream(sock, true);
                writer = new StreamWriter(stream) { AutoFlush = true };
                var reader = new StreamReader(stream);
                new Thread(() =>
                {
                    try
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            try
                            {
                                using var doc = JsonDocument.Parse(line);
                                if (doc.RootElement.TryGetProperty("request_id", out var rid) && rid.TryGetInt32(out var id))
                                {
                                    lock (pending)
                                    {
                                        if (pending.Remove(id, out var tcs)) tcs.TrySetResult(doc.RootElement.Clone());
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                    FailAll();
                }) { IsBackground = true, Name = "mpv-ipc" }.Start();
                return true;
            }
            catch
            {
                try { mpv?.Kill(true); } catch { }
                mpv = null;
                writer = null;
                return false;
            }
        }
    }

    static void FailAll()
    {
        lock (pending)
        {
            foreach (var kv in pending) kv.Value.TrySetResult(default);
            pending.Clear();
        }
    }

    static JsonElement? Cmd(params object[] args)
    {
        if (!EnsureStarted()) return null;
        int id;
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (pending) { id = nextId++; pending[id] = tcs; }
        try
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["command"] = args,
                ["request_id"] = id
            });
            lock (gate) writer?.WriteLine(payload);
        }
        catch
        {
            lock (pending) pending.Remove(id);
            return null;
        }
        if (tcs.Task.Wait(1500)) return tcs.Task.Result;
        lock (pending) pending.Remove(id);
        return null;
    }

    static bool Ok(JsonElement? reply) => reply is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("error", out var err) && err.GetString() == "success";

    static JsonElement? Prop(string name)
    {
        var r = Cmd("get_property", name);
        if (!Ok(r)) return null;
        return r.Value.TryGetProperty("data", out var d) ? d : null;
    }

    static double? Num(string name)
    {
        var d = Prop(name);
        if (d == null) return null;
        if (d.Value.ValueKind == JsonValueKind.Number) return d.Value.GetDouble();
        if (d.Value.ValueKind == JsonValueKind.String && double.TryParse(d.Value.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return v;
        return null;
    }

    static bool IsPaused()
    {
        var d = Prop("pause");
        return d?.ValueKind == JsonValueKind.True;
    }

    /// <summary>Replaces the playlist with <paramref name="files"/> and starts playing at <paramref name="index"/>.</summary>
    public static bool Play(IReadOnlyList<string> files, int index)
    {
        if (files.Count == 0 || index < 0 || index >= files.Count) return false;
        if (!Ok(Cmd("stop"))) return false;
        // "append" only queues; playing starts with the chosen track, not with the first one of the folder
        foreach (var f in files) if (!Ok(Cmd("loadfile", f, "append"))) return false;
        if (!Ok(Cmd("set_property", "playlist-pos", index))) return false;
        Cmd("set_property", "pause", false);
        return true;
    }

    public static void Stop() { if (mpv is { HasExited: false }) Cmd("stop"); }

    public static void TogglePause() => Cmd("set_property", "pause", !IsPaused());

    public static void SetVolume(double percent) => Cmd("set_property", "volume", Math.Clamp(percent, 0, 130));

    public static void SeekFraction(double fraction)
    {
        var dur = Num("duration") ?? 0;
        if (dur <= 0) return;
        Cmd("seek", Math.Clamp(fraction, 0, 1) * dur, "absolute");
    }

    /// <summary>Next track in the folder playlist; wraps to the first one after the last.</summary>
    public static void Next()
    {
        var pos = Num("playlist-pos");
        var count = Num("playlist-count");
        if (pos == null || count == null || count <= 0) return;
        if (pos >= count - 1) Cmd("set_property", "playlist-pos", 0);
        else Cmd("playlist-next", "weak");
    }

    public static void Previous()
    {
        var pos = Num("playlist-pos");
        var count = Num("playlist-count");
        if (pos == null || count == null || count <= 0) return;
        if (pos <= 0) Cmd("set_property", "playlist-pos", (int)count - 1);
        else Cmd("playlist-prev", "weak");
    }

    public static State Snapshot()
    {
        if (mpv == null || mpv.HasExited) return new State(false, null, 0, 0, true);
        var path = Prop("path");
        if (path?.ValueKind != JsonValueKind.String) return new State(false, null, 0, 0, true);
        var p = path.Value.GetString();
        if (string.IsNullOrEmpty(p)) return new State(false, null, 0, 0, true);
        double pos = Math.Max(0, Num("time-pos") ?? 0);
        double dur = Num("duration") ?? 0;
        return new State(true, p, pos, dur, IsPaused());
    }
}
