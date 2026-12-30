using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal static class TinyAsr
{
    private const string Dll = "tinyasr";
    public const int ErrSize = 1024;

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint tinyasr_version();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_load_file(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string asrPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string vadPath,
        IntPtr err, nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tinyasr_set_para_file(
        IntPtr models,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string paraPath,
        IntPtr err, nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_free(IntPtr models);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint tinyasr_chunk_ms(IntPtr models);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint tinyasr_lang_count(IntPtr models);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_lang(IntPtr models, uint index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_set_threads(IntPtr models, uint threads);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_file_new(
        IntPtr models, [MarshalAs(UnmanagedType.LPUTF8Str)] string lang, uint beam, IntPtr err, nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_file_push(IntPtr file, float[] pcm, nuint n);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_file_finish(IntPtr file);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_file_next(IntPtr file);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_file_free(IntPtr file);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_session_new(
        IntPtr models, [MarshalAs(UnmanagedType.LPUTF8Str)] string lang, IntPtr clock, uint beam, int lowCpu,
        IntPtr err, nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_session_push(IntPtr session, float[] pcm, nuint n);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_session_finish(IntPtr session);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_session_free(IntPtr session);
}

internal sealed record TestCase(string Name, string Lang, string Text);

internal sealed record Wav(float[] Samples, int SampleRate, double DurationSeconds);

internal static class Program
{
    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string modelsDir = Path.Combine(root, "models");
        string audioDir = Path.Combine(root, "audio");
        string asrPath = Path.Combine(modelsDir, "en-ru-uk.tzf");
        string vadPath = Path.Combine(modelsDir, "silero_vad.onnx");
        string paraPath = Path.Combine(modelsDir, "tinypar.tpar");

        Console.WriteLine($"tinyasr library version: {TinyAsr.tinyasr_version()}");
        IntPtr err = Marshal.AllocHGlobal(TinyAsr.ErrSize);
        try
        {
            var sw = Stopwatch.StartNew();
            IntPtr models = TinyAsr.tinyasr_load_file(asrPath, vadPath, err, TinyAsr.ErrSize);
            if (models == IntPtr.Zero)
            {
                Console.WriteLine("LOAD ERROR: " + ReadErr(err));
                return 1;
            }

            long loadMs = sw.ElapsedMilliseconds;
            uint langCount = TinyAsr.tinyasr_lang_count(models);
            var langs = new List<string>();
            for (uint i = 0; i < langCount; i++)
            {
                langs.Add(Marshal.PtrToStringUTF8(TinyAsr.tinyasr_lang(models, i)) ?? "?");
            }

            Console.WriteLine($"Loaded in {loadMs} ms, languages: {string.Join(", ", langs)}, chunk_ms={TinyAsr.tinyasr_chunk_ms(models)}");
            WriteErr(err);
            if (TinyAsr.tinyasr_set_para_file(models, paraPath, err, TinyAsr.ErrSize) == 1)
            {
                Console.WriteLine("Paragraph model loaded.");
            }
            else
            {
                Console.WriteLine("Paragraph model failed: " + ReadErr(err));
            }

            WriteErr(err);
            int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            TinyAsr.tinyasr_set_threads(models, (uint)threads);
            Console.WriteLine($"Threads: {threads}; CPU cores: {Environment.ProcessorCount}");

            var cases = JsonSerializer.Deserialize<List<TestCase>>(
                await File.ReadAllTextAsync(Path.Combine(audioDir, "cases.json")),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

            Console.WriteLine();
            Console.WriteLine("================ FILE MODE (full-context, beam=4) ================");
            foreach (TestCase c in cases)
            {
                Wav wav = ReadWav(Path.Combine(audioDir, c.Name + ".wav"));
                var timer = Stopwatch.StartNew();
                IntPtr file = TinyAsr.tinyasr_file_new(models, c.Lang, 4, err, TinyAsr.ErrSize);
                if (file == IntPtr.Zero)
                {
                    Console.WriteLine($"[{c.Name}] file_new error: {ReadErr(err)}");
                    continue;
                }

                var pieces = new List<string>();
                int chunk = 16000 / 2;
                for (int offset = 0; offset < wav.Samples.Length; offset += chunk)
                {
                    int n = Math.Min(chunk, wav.Samples.Length - offset);
                    float[] part = new float[n];
                    Array.Copy(wav.Samples, offset, part, 0, n);
                    TinyAsr.tinyasr_file_push(file, part, (nuint)n);
                    DrainFile(file, pieces);
                }

                TinyAsr.tinyasr_file_finish(file);
                DrainFile(file, pieces);
                TinyAsr.tinyasr_file_free(file);
                timer.Stop();
                string text = JoinPieces(pieces);
                double audioSec = wav.Samples.Length / 16000d;
                Console.WriteLine($"[{c.Name}] {timer.ElapsedMilliseconds} ms for {audioSec:F2}s audio ({audioSec / Math.Max(0.001, timer.Elapsed.TotalSeconds):F1}x realtime)");
                Console.WriteLine($"  REF: {c.Text}");
                Console.WriteLine($"  ASR: {text}");
                Console.WriteLine($"  WER={WordErrorRate(c.Text, text):P1} CER={CharErrorRate(c.Text, text):P1}");
            }

            Console.WriteLine();
            Console.WriteLine("================ STREAMING MODE (live session, beam=4) ================");
            foreach (TestCase c in cases)
            {
                Wav wav = ReadWav(Path.Combine(audioDir, c.Name + ".wav"));
                var timer = Stopwatch.StartNew();
                IntPtr session = TinyAsr.tinyasr_session_new(models, c.Lang, IntPtr.Zero, 4, 0, err, TinyAsr.ErrSize);
                if (session == IntPtr.Zero)
                {
                    Console.WriteLine($"[{c.Name}] session_new error: {ReadErr(err)}");
                    continue;
                }

                var state = new StreamState();
                int chunkSamples = 5120;
                int updates = 0;
                long firstPreviewMs = -1;
                double maxPushMs = 0;
                for (int offset = 0; offset < wav.Samples.Length; offset += chunkSamples)
                {
                    int n = Math.Min(chunkSamples, wav.Samples.Length - offset);
                    float[] part = new float[n];
                    Array.Copy(wav.Samples, offset, part, 0, n);
                    long pushStart = Stopwatch.GetTimestamp();
                    IntPtr jsonPtr = TinyAsr.tinyasr_session_push(session, part, (nuint)n);
                    double pushMs = Stopwatch.GetElapsedTime(pushStart).TotalMilliseconds;
                    maxPushMs = Math.Max(maxPushMs, pushMs);
                    string? preview = ApplySessionEvents(session, jsonPtr, state, out bool changed);
                    if (changed && preview is not null)
                    {
                        updates++;
                        if (firstPreviewMs < 0)
                        {
                            firstPreviewMs = timer.ElapsedMilliseconds;
                        }
                    }
                }

                IntPtr finishPtr = TinyAsr.tinyasr_session_finish(session);
                string? finalPreview = ApplySessionEvents(session, finishPtr, state, out _);
                TinyAsr.tinyasr_session_free(session);
                timer.Stop();
                string finalText = JoinPieces(state.Committed);
                string liveText = finalPreview ?? JoinPieces(state.Committed);
                double audioSec = wav.Samples.Length / 16000d;
                Console.WriteLine($"[{c.Name}] {timer.ElapsedMilliseconds} ms for {audioSec:F2}s audio ({audioSec / Math.Max(0.001, timer.Elapsed.TotalSeconds):F1}x realtime), updates={updates}, firstPreview={firstPreviewMs} ms, maxPush={maxPushMs:F1} ms");
                Console.WriteLine($"  REF:   {c.Text}");
                Console.WriteLine($"  FINAL: {finalText}");
                Console.WriteLine($"  WER={WordErrorRate(c.Text, finalText):P1} CER={CharErrorRate(c.Text, finalText):P1}");
                if (!string.Equals(liveText, finalText, StringComparison.Ordinal))
                {
                    Console.WriteLine($"  LAST LIVE: {liveText}");
                }
            }

            TinyAsr.tinyasr_free(models);
            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(err);
        }
    }

    private sealed class StreamState
    {
        public List<string> Committed { get; } = new();
        public List<string> Partial { get; set; } = new();
    }

    private static string? ApplySessionEvents(IntPtr session, IntPtr jsonPtr, StreamState state, out bool changed)
    {
        changed = false;
        if (jsonPtr == IntPtr.Zero)
        {
            return null;
        }

        string? json = Marshal.PtrToStringUTF8(jsonPtr);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement ev in doc.RootElement.EnumerateArray())
        {
            string type = ev.GetProperty("type").GetString() ?? string.Empty;
            if (type == "commit")
            {
                var words = ReadWords(ev, "words");
                state.Committed.AddRange(words);
                state.Partial = new List<string>();
                changed = true;
            }
            else if (type == "replace")
            {
                var words = ReadWords(ev, "words");
                state.Committed.Clear();
                state.Committed.AddRange(words);
                state.Partial = new List<string>();
                changed = true;
            }
            else if (type == "partial")
            {
                var words = ReadWords(ev, "open");
                words.AddRange(ReadWords(ev, "tail"));
                state.Partial = words;
                changed = true;
            }
            else if (type == "eou")
            {
                changed = true;
            }
        }

        return JoinPieces(state.Committed.Concat(state.Partial));
    }

    private static List<string> ReadWords(JsonElement ev, string property)
    {
        var result = new List<string>();
        if (ev.TryGetProperty(property, out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement word in arr.EnumerateArray())
            {
                if (word.TryGetProperty("text", out JsonElement text))
                {
                    string? t = text.GetString();
                    if (!string.IsNullOrEmpty(t))
                    {
                        result.Add(t);
                    }
                }
            }
        }

        return result;
    }

    private static void DrainFile(IntPtr file, List<string> pieces)
    {
        while (true)
        {
            IntPtr ptr = TinyAsr.tinyasr_file_next(file);
            if (ptr == IntPtr.Zero)
            {
                break;
            }

            string? json = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrWhiteSpace(json))
            {
                continue;
            }

            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("text", out JsonElement text))
                    {
                        string? t = text.GetString();
                        if (!string.IsNullOrEmpty(t))
                        {
                            pieces.Add(t);
                        }
                    }
                }
            }
        }
    }

    private static string JoinPieces(IEnumerable<string> pieces)
    {
        var sb = new StringBuilder();
        foreach (string piece in pieces)
        {
            if (string.IsNullOrEmpty(piece))
            {
                continue;
            }

            if (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]) && !char.IsWhiteSpace(piece[0]) && piece[0] != '.' && piece[0] != ',' && piece[0] != '!' && piece[0] != '?' && piece[0] != ':' && piece[0] != ';')
            {
                sb.Append(' ');
            }

            sb.Append(piece);
        }

        return sb.ToString().Trim();
    }

    private static string ReadErr(IntPtr err) => Marshal.PtrToStringUTF8(err) ?? string.Empty;

    private static void WriteErr(IntPtr err)
    {
        string text = ReadErr(err);
        if (!string.IsNullOrWhiteSpace(text))
        {
            Console.WriteLine("  native message: " + text);
        }
    }

    private static Wav ReadWav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 44 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
        {
            throw new InvalidDataException("Not a RIFF/WAVE file: " + path);
        }

        int pos = 12;
        int sampleRate = 0;
        short channels = 0;
        short bits = 0;
        int dataOffset = -1;
        int dataLength = 0;
        while (pos + 8 <= bytes.Length)
        {
            string id = Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BitConverter.ToInt32(bytes, pos + 4);
            pos += 8;
            if (id == "fmt ")
            {
                short format = BitConverter.ToInt16(bytes, pos);
                channels = BitConverter.ToInt16(bytes, pos + 2);
                sampleRate = BitConverter.ToInt32(bytes, pos + 4);
                bits = BitConverter.ToInt16(bytes, pos + 14);
                if (format != 1 || channels != 1 || bits != 16)
                {
                    throw new InvalidDataException($"Unsupported WAV format: fmt={format} ch={channels} bits={bits}");
                }
            }
            else if (id == "data")
            {
                dataOffset = pos;
                dataLength = Math.Min(size, bytes.Length - pos);
            }

            pos += size + (size & 1);
        }

        if (dataOffset < 0 || sampleRate != 16000)
        {
            throw new InvalidDataException($"Unsupported WAV: offset={dataOffset} rate={sampleRate}");
        }

        int count = dataLength / 2;
        float[] samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            samples[i] = BitConverter.ToInt16(bytes, dataOffset + i * 2) / 32768f;
        }

        return new Wav(samples, sampleRate, count / 16000d);
    }

    private static string Normalize(string text)
    {
        var sb = new StringBuilder();
        foreach (char ch in text.ToLowerInvariant().Replace('ё', 'е'))
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
            else if (char.IsWhiteSpace(ch))
            {
                sb.Append(' ');
            }
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static double WordErrorRate(string reference, string hypothesis)
    {
        string[] r = Normalize(reference).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] h = Normalize(hypothesis).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return r.Length == 0 ? 0 : (double)Levenshtein(r, h) / r.Length;
    }

    private static double CharErrorRate(string reference, string hypothesis)
    {
        string r = Normalize(reference).Replace(" ", string.Empty);
        string h = Normalize(hypothesis).Replace(" ", string.Empty);
        return r.Length == 0 ? 0 : (double)Levenshtein(r.ToCharArray(), h.ToCharArray()) / r.Length;
    }

    private static int Levenshtein<T>(IReadOnlyList<T> a, IReadOnlyList<T> b)
    {
        if (a.Count == 0) return b.Count;
        if (b.Count == 0) return a.Count;
        var prev = new int[b.Count + 1];
        var cur = new int[b.Count + 1];
        for (int j = 0; j <= b.Count; j++) prev[j] = j;
        for (int i = 1; i <= a.Count; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Count; j++)
            {
                int cost = EqualityComparer<T>.Default.Equals(a[i - 1], b[j - 1]) ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }

            (prev, cur) = (cur, prev);
        }

        return prev[b.Count];
    }
}
