using System.Runtime.InteropServices;
using Ansible.Core;

namespace Ansible.Tests;

internal sealed record NativeTestPaths(string Library, string Catalog, string Models, string Sample)
{
    internal static NativeTestPaths Current() =>
        Resolve(OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture,
            Environment.GetEnvironmentVariable("DICTATION_NATIVE_DIRECTORY"),
            Environment.GetEnvironmentVariable("DICTATION_MODELS_DIRECTORY"),
            Environment.GetEnvironmentVariable("DICTATION_SAMPLE_PATH"));

    internal static NativeTestPaths Resolve(bool windows, Architecture processArchitecture,
        string? nativeDirectory = null, string? modelsDirectory = null, string? samplePath = null)
    {
        NativeCpu.ValidatePlatform(windows, processArchitecture);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "tools", "audio-models.json")))
            directory = directory.Parent;
        var root = directory?.FullName
            ?? throw new DirectoryNotFoundException("Run native integration tests in the application workspace.");
        var runtime = Path.Combine(root, ".runtime");
        var native = processArchitecture == Architecture.Arm64 ? "native-arm64" : "native";
        return new(
            Path.Combine(nativeDirectory ?? Path.Combine(runtime, native), "audiocpp.dll"),
            Path.Combine(root, "tools", "audio-models.json"),
            modelsDirectory ?? Path.Combine(runtime, "models"),
            samplePath ?? Path.Combine(runtime, "validation", "sample_16k.wav"));
    }

    internal static NativeTestPaths? ForDiscovery(out string? skip)
    {
        try
        {
            skip = null;
            return Current();
        }
        catch (PlatformNotSupportedException error)
        {
            skip = error.Message;
            return null;
        }
    }
}
