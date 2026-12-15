using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace MeowChan.Build;

public sealed class BundleLanguagePacks : Microsoft.Build.Utilities.Task
{
    private const string ResourcePrefix = "MeowChan.Desktop.Localization.Packs.";

    [Required] public string SourceDirectory { get; set; } = null!;
    [Required] public string OutputDirectory { get; set; } = null!;
    [Output] public ITaskItem[] Resources { get; private set; } = [];

    public override bool Execute()
    {
        Directory.CreateDirectory(OutputDirectory);
        List<ITaskItem> resources = [];
        List<LanguageMetadata> languages = [];
        foreach (string path in Directory.GetFiles(SourceDirectory, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                (LanguageMetadata metadata, ITaskItem resource) = BundlePack(path);
                languages.Add(metadata);
                resources.Add(resource);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException
                or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                Log.LogError("Language pack {0}: {1}", path, exception.Message);
            }
        }
        if (Log.HasLoggedErrors) return false;

        resources.Add(WriteResource("index.json", JsonSerializer.SerializeToUtf8Bytes(languages)));
        Resources = resources.ToArray();
        return true;
    }

    private (LanguageMetadata Metadata, ITaskItem Resource) BundlePack(string path)
    {
        using FileStream input = File.OpenRead(path);
        using JsonDocument document = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 8 });
        JsonElement metadata = document.RootElement;
        string code = metadata.GetProperty("code").GetString()!;
        string name = metadata.GetProperty("nativeName").GetString()!.Trim();
        if (code != Path.GetFileNameWithoutExtension(path))
            throw new InvalidDataException("The pack code must match its filename.");

        input.Position = 0;
        using MemoryStream compressed = new();
        using (GZipStream zip = new(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            input.CopyTo(zip);
        return (new(code, name), WriteResource(code + ".json.gz", compressed.ToArray()));
    }

    private ITaskItem WriteResource(string name, byte[] contents)
    {
        string path = Path.Combine(OutputDirectory, name);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(contents))
            File.WriteAllBytes(path, contents);
        return new TaskItem(path, new Dictionary<string, string>
        {
            ["LogicalName"] = ResourcePrefix + name,
            ["WithCulture"] = "false"
        });
    }

    private sealed record LanguageMetadata(string Code, string NativeName);
}

public sealed class ValidateLanguagePacks : Microsoft.Build.Utilities.Task
{
    [Required] public string DesktopAssembly { get; set; } = null!;

    public override bool Execute()
    {
        // Run the desktop's validator against the embedded bytes and the actual English catalog.
        // Load into a collectible context so incremental builds can replace the desktop assembly.
        AssemblyLoadContext context = new("ValidateBundledLanguagePacks", isCollectible: true);
        try
        {
            using FileStream stream = File.OpenRead(DesktopAssembly);
            Assembly assembly = context.LoadFromStream(stream);
            MethodInfo validate = assembly.GetType("MeowChan.Desktop.Localization.Texts", throwOnError: true)!
                .GetMethod("ValidateBundledPacks", BindingFlags.Static | BindingFlags.NonPublic)!;
            foreach (string error in (string[])validate.Invoke(null, null)!)
                Log.LogError("{0}", error);
        }
        finally { context.Unload(); }
        return !Log.HasLoggedErrors;
    }
}
