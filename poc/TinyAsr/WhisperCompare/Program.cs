using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Whisper.net;
using Whisper.net.LibraryLoader;

internal sealed record TestCase(string Name, string Lang, string Text);

internal static class Program
{
    private static async Task Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        RuntimeOptions.RuntimeLibraryOrder = new List<RuntimeLibrary> { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu };
        _ = WhisperFactory.GetRuntimeInfo();
        bool gpu = RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan;
        Console.WriteLine($"Whisper runtime: {RuntimeOptions.LoadedLibrary} (gpu={gpu})");
        string audioDir = @"C:\WORK\PuntoVoice\poc\TinyAsr\audio";
        var cases = JsonSerializer.Deserialize<List<TestCase>>(
            await File.ReadAllTextAsync(Path.Combine(audioDir, "cases.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        foreach (string modelId in new[] { "small", "base" })
        {
            string modelPath = Path.Combine(@"C:\Users\Duke\AppData\Local\PuntoVoice\models", $"ggml-{modelId}.bin");
            if (!File.Exists(modelPath))
            {
                Console.WriteLine("missing " + modelPath);
                continue;
            }

            using var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = gpu });
            Console.WriteLine($"=== Whisper {modelId} ({RuntimeOptions.LoadedLibrary}) ===");
            foreach (TestCase c in cases)
            {
                (float[] samples, double audioSec) = ReadWav(Path.Combine(audioDir, c.Name + ".wav"));
                using WhisperProcessor processor = factory.CreateBuilder()
                    .WithLanguage(c.Lang)
                    .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
                    .WithNoContext()
                    .Build();
                var sw = Stopwatch.StartNew();
                var sb = new StringBuilder();
                await foreach (var segment in processor.ProcessAsync(samples))
                {
                    sb.Append(segment.Text);
                }

                sw.Stop();
                string text = sb.ToString().Trim();
                Console.WriteLine($"[{c.Name}] {sw.ElapsedMilliseconds} ms for {audioSec:F2}s ({audioSec / Math.Max(0.001, sw.Elapsed.TotalSeconds):F1}x) WER={WordErrorRate(c.Text, text):P1} CER={CharErrorRate(c.Text, text):P1}");
                Console.WriteLine("  ASR: " + text);
            }
        }
    }

    private static (float[] Samples, double Seconds) ReadWav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int pos = 12, dataOffset = -1, dataLength = 0;
        while (pos + 8 <= bytes.Length)
        {
            string id = Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BitConverter.ToInt32(bytes, pos + 4);
            pos += 8;
            if (id == "data")
            {
                dataOffset = pos;
                dataLength = Math.Min(size, bytes.Length - pos);
            }

            pos += size + (size & 1);
        }

        int count = dataLength / 2;
        float[] samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            samples[i] = BitConverter.ToInt16(bytes, dataOffset + i * 2) / 32768f;
        }

        return (samples, count / 16000d);
    }

    private static string Normalize(string text)
    {
        var sb = new StringBuilder();
        foreach (char ch in text.ToLowerInvariant().Replace('ё', 'е'))
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (char.IsWhiteSpace(ch)) sb.Append(' ');
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static double WordErrorRate(string reference, string hypothesis)
    {
        string[] r = Normalize(reference).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] h = Normalize(hypothesis).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return r.Length == 0 ? 0 : (double)Lev(r, h) / r.Length;
    }

    private static double CharErrorRate(string reference, string hypothesis)
    {
        string r = Normalize(reference).Replace(" ", string.Empty);
        string h = Normalize(hypothesis).Replace(" ", string.Empty);
        return r.Length == 0 ? 0 : (double)Lev(r.ToCharArray(), h.ToCharArray()) / r.Length;
    }

    private static int Lev<T>(IReadOnlyList<T> a, IReadOnlyList<T> b)
    {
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
