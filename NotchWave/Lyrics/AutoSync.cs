using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace NotchWave.Lyrics;

/// <summary>
/// Auto sync: times your lyrics by listening to the song with a speech-recognition AI
/// (OpenAI's Whisper, via the open-source whisper.cpp) that runs entirely on this PC.
///
/// It isn't part of the installer: the first time you choose Auto sync, NotchWave asks, and
/// only then downloads it (the whisper.cpp program from its GitHub releases and the "base"
/// model, about 150 MB together) to %LOCALAPPDATA%\NotchWave\ai. Nothing is sent anywhere.
///
/// How a song is synced: while it plays from the start, what comes out of the speakers is
/// recorded to a temporary file; Whisper writes down the words it hears and when; those are
/// matched to your lines (allowing for mishearings); each line starts where its first word
/// was heard, and lines it couldn't hear are fitted in between. The recording is deleted.
/// </summary>
public static class AutoSync
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave", "ai");
    private static string ModelPath => Path.Combine(Folder, "ggml-base.bin");
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin";
    private const string ReleasesUrl = "https://api.github.com/repos/ggml-org/whisper.cpp/releases?per_page=20";
    public const string DownloadSize = "about 150 MB";

    private static readonly HttpClient http = CreateHttp();
    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersion.UserAgent);
        return c;
    }

    /// <summary>The whisper.cpp program, if downloaded.</summary>
    private static string? Program()
    {
        string bin = Path.Combine(Folder, "bin");
        if (!Directory.Exists(bin)) return null;
        foreach (var name in new[] { "whisper-cli.exe", "main.exe" })
        {
            var found = Directory.EnumerateFiles(bin, name, SearchOption.AllDirectories).FirstOrDefault();
            if (found != null) return found;
        }
        return null;
    }

    public static bool Installed => Program() != null && File.Exists(ModelPath);

    /// <summary>Downloads the program and the model. <paramref name="progress"/> gets 0…1 and a line saying what's happening.</summary>
    public static async Task InstallAsync(Action<double, string> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Folder);

        // 1. The program: the plain Windows x64 build from whisper.cpp's newest release that
        //    has one (the numbered version releases may carry none; the builds come in their own).
        if (Program() == null)
        {
            progress(0, "Finding the latest whisper.cpp…");
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.SendAsync(request, cancel);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            string? zipUrl = null;
            foreach (var release in doc.RootElement.EnumerateArray()) // newest first
            {
                if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
                int best = 0;
                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    int score = WindowsBuild(name);
                    if (score > best) { best = score; zipUrl = asset.GetProperty("browser_download_url").GetString(); }
                }
                if (zipUrl != null) break;
            }
            if (zipUrl == null) throw new InvalidOperationException("whisper.cpp has no Windows build right now.");
            string zip = Path.Combine(Folder, "whisper.zip");
            await Download(zipUrl, zip, p => progress(p * 0.1, "Downloading the program…"), cancel);
            string bin = Path.Combine(Folder, "bin");
            if (Directory.Exists(bin)) Directory.Delete(bin, true);
            ZipFile.ExtractToDirectory(zip, bin);
            File.Delete(zip);
            if (Program() == null) throw new InvalidOperationException("The whisper.cpp download didn't contain the program.");
        }

        // 2. The model.
        if (!File.Exists(ModelPath))
        {
            string part = ModelPath + ".part";
            await Download(ModelUrl, part, p => progress(0.1 + p * 0.9, $"Downloading the AI model… {p * 100:0}%"), cancel);
            File.Move(part, ModelPath, overwrite: true);
        }
        progress(1, "Ready");
    }

    /// <summary>
    /// How good a release file is for us (0: not usable): a Windows x64 zip that runs on any PC —
    /// not one for a particular graphics card (CUDA, Vulkan…) and not ARM.
    /// </summary>
    private static int WindowsBuild(string name)
    {
        string n = name.ToLowerInvariant();
        if (!n.EndsWith(".zip") || !n.Contains("x64") || !n.Contains("bin")) return 0;
        if (n.Contains("arm") || n.Contains("cuda") || n.Contains("cublas") || n.Contains("vulkan") || n.Contains("hip") || n.Contains("sycl") || n.Contains("opencl")) return 0;
        int score = 1;
        if (n.Contains("win")) score += 2;
        if (n.Contains("cpu")) score += 2;
        if (n.Contains("blas")) score -= 1; // works, but the plain one is simpler
        return Math.Max(1, score);
    }

    private static async Task Download(string url, string path, Action<double> progress, CancellationToken cancel)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? -1;
        await using var source = await response.Content.ReadAsStreamAsync(cancel);
        await using var target = File.Create(path);
        var buffer = new byte[1 << 16];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancel)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancel);
            done += read;
            if (total > 0) progress(done / (double)total);
        }
    }

    // ---------- recording what the speakers play ----------

    /// <summary>Records what comes out of the speakers until <see cref="Stop"/>.</summary>
    public sealed class Recorder : IDisposable
    {
        private readonly WasapiLoopbackCapture capture = new();
        private readonly WaveFileWriter writer;
        private readonly object gate = new();
        private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool closed;
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"notchwave-{Guid.NewGuid():N}.wav");

        public Recorder()
        {
            writer = new WaveFileWriter(Path, capture.WaveFormat);
            capture.DataAvailable += (_, e) =>
            {
                lock (gate) { if (!closed) writer.Write(e.Buffer, 0, e.BytesRecorded); }
            };
            capture.RecordingStopped += (_, _) => stopped.TrySetResult();
            capture.StartRecording();
        }

        /// <summary>
        /// Stops recording and closes the file properly (so it can be read): waits for the
        /// recording to really stop — the last sound arrives a moment after asking — then
        /// finishes the file.
        /// </summary>
        public async Task StopAsync()
        {
            try { capture.StopRecording(); } catch { }
            await Task.WhenAny(stopped.Task, Task.Delay(3000));
            Close();
        }

        private void Close()
        {
            lock (gate)
            {
                if (closed) return;
                closed = true;
                writer.Dispose(); // writes the file's header and lets go of it
            }
        }

        public void Dispose()
        {
            try { capture.StopRecording(); } catch { }
            Close();
            capture.Dispose();
        }
    }

    // ---------- hearing the words, and matching them to the lines ----------

    private sealed record Heard(string Word, double At);

    /// <summary>
    /// Times <paramref name="lines"/> from a recording that started at <paramref name="startedAt"/>
    /// seconds into the song. Returns (time, line) for every line, or throws if nothing was heard.
    /// </summary>
    public static async Task<List<(double Time, string Text)>> SyncAsync(string recording, double startedAt, List<string> lines, double songSeconds, Action<string> status, CancellationToken cancel)
    {
        string program = Program() ?? throw new InvalidOperationException("Auto sync isn't installed.");
        string wav = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"notchwave-{Guid.NewGuid():N}-16k.wav");
        string outBase = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"notchwave-{Guid.NewGuid():N}");
        try
        {
            // Whisper wants 16 kHz mono.
            status("Preparing the recording…");
            await Task.Run(() =>
            {
                using var reader = new WaveFileReader(recording);
                ISampleProvider samples = reader.ToSampleProvider();
                if (samples.WaveFormat.Channels == 2) samples = new StereoToMonoSampleProvider(samples);
                else if (samples.WaveFormat.Channels > 2) samples = new MultiplexingSampleProvider(new[] { samples }, 1);
                WaveFileWriter.CreateWaveFile16(wav, new WdlResamplingSampleProvider(samples, 16000));
            }, cancel);

            // Word by word, with times.
            status("Listening for the words… (this can take a minute)");
            var info = new ProcessStartInfo(program)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = System.IO.Path.GetDirectoryName(program)!,
            };
            foreach (var a in new[] { "-m", ModelPath, "-f", wav, "-l", "auto", "-ml", "1", "-sow", "-oj", "-of", outBase, "-t", Math.Max(2, Environment.ProcessorCount - 1).ToString(CultureInfo.InvariantCulture) })
                info.ArgumentList.Add(a);
            using (var run = Process.Start(info) ?? throw new InvalidOperationException("Couldn't start whisper.cpp."))
            {
                _ = run.StandardOutput.ReadToEndAsync(cancel);
                _ = run.StandardError.ReadToEndAsync(cancel);
                using var stop = cancel.Register(() => { try { run.Kill(true); } catch { } });
                await run.WaitForExitAsync(cancel);
                if (run.ExitCode != 0) throw new InvalidOperationException($"whisper.cpp stopped with code {run.ExitCode}.");
            }

            var heard = ReadWords(outBase + ".json", startedAt);
            if (heard.Count < 3) throw new InvalidOperationException("It couldn't make out the words in this song.");
            status("Matching the words to your lines…");
            return Align(lines, heard, songSeconds);
        }
        finally
        {
            foreach (var f in new[] { wav, outBase + ".json" }) { try { File.Delete(f); } catch { } }
        }
    }

    private static List<Heard> ReadWords(string json, double startedAt)
    {
        var words = new List<Heard>();
        using var doc = JsonDocument.Parse(File.ReadAllText(json));
        if (!doc.RootElement.TryGetProperty("transcription", out var list)) return words;
        foreach (var seg in list.EnumerateArray())
        {
            string text = seg.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
            if (!seg.TryGetProperty("offsets", out var o) || !o.TryGetProperty("from", out var from)) continue;
            double at = startedAt + from.GetDouble() / 1000.0;
            foreach (var w in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string n = Normal(w);
                if (n.Length > 0 && !n.StartsWith('[')) words.Add(new Heard(n, at));
            }
        }
        return words;
    }

    /// <summary>A word reduced for comparing: lower case, letters and digits only, accents dropped.</summary>
    private static string Normal(string word)
    {
        var sb = new StringBuilder();
        foreach (char c in word.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark && c < 0x900) continue; // keep Hindi marks
            if (char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static bool Similar(string a, string b)
    {
        if (a == b) return true;
        if (a.Length < 3 || b.Length < 3) return false;
        int max = a.Length >= 6 ? 2 : 1;
        if (Math.Abs(a.Length - b.Length) > max) return false;
        var d = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) d[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = d[0];
            d[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int keep = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = keep;
            }
        }
        return d[b.Length] <= max;
    }

    /// <summary>
    /// Matches the lyrics' words to the heard words in order (the longest chain of matches,
    /// allowing mishearings), then times each line by its first matched word; lines with no
    /// match are spread between their neighbours by length.
    /// </summary>
    private static List<(double, string)> Align(List<string> lines, List<Heard> heard, double songSeconds)
    {
        var words = new List<(string Word, int Line)>();
        for (int l = 0; l < lines.Count; l++)
            foreach (var w in lines[l].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string n = Normal(w);
                if (n.Length > 0) words.Add((n, l));
            }

        // The longest chain of matching words, in order (dynamic programming).
        int a = words.Count, b = heard.Count;
        var score = new int[a + 1, b + 1];
        for (int i = a - 1; i >= 0; i--)
            for (int j = b - 1; j >= 0; j--)
                score[i, j] = Similar(words[i].Word, heard[j].Word) ? score[i + 1, j + 1] + 1 : Math.Max(score[i + 1, j], score[i, j + 1]);
        var lineTime = new double?[lines.Count];
        for (int i = 0, j = 0; i < a && j < b;)
        {
            if (Similar(words[i].Word, heard[j].Word) && score[i, j] == score[i + 1, j + 1] + 1)
            {
                lineTime[words[i].Line] ??= heard[j].At;
                i++; j++;
            }
            else if (score[i + 1, j] >= score[i, j + 1]) i++;
            else j++;
        }

        // Keep the times in order (a stray early match can't jump a line back).
        double last = -1;
        for (int l = 0; l < lines.Count; l++)
        {
            if (lineTime[l] is double t && t <= last) lineTime[l] = null;
            else if (lineTime[l] is double t2) last = t2;
        }

        // Fill the gaps: lines between two timed ones share the time by length.
        double Weight(string s) => LyricsMaker.Syllables(s) + 1.5;
        var result = new List<(double, string)>();
        int k = 0;
        while (k < lines.Count)
        {
            if (lineTime[k] is double t) { result.Add((t, lines[k])); k++; continue; }
            int end = k;
            while (end < lines.Count && lineTime[end] == null) end++;
            double from = k > 0 ? (lineTime[k - 1] ?? 0) + 1 : Math.Max(0, (end < lines.Count ? lineTime[end]!.Value : songSeconds) - (end - k) * 3);
            double to = end < lines.Count ? lineTime[end]!.Value : Math.Max(from + 2, songSeconds - 5);
            double total = Enumerable.Range(k, end - k).Sum(i => Weight(lines[i])), at = from;
            for (int i = k; i < end; i++)
            {
                result.Add((at, lines[i]));
                at += Weight(lines[i]) / total * Math.Max(1, to - from);
            }
            k = end;
        }
        return result;
    }
}
