using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginProtocol;
using MeowChan.TestSupport;

namespace MeowChan.PluginRuntime.Tests;

// The worker's describe-time check (PluginSdkBinding): a plugin binary built against another MeowChan.PluginSdk build
// (the 16 Nov 2026 Danbooru "plugin-error" was an 11 Nov build calling a BooruSearchPage constructor that today's SDK
// no longer has) is named before its first call instead of failing there with a MissingMethodException.
public sealed class PluginSdkBindingTests
{
    [Fact]
    public void TheShippedDanbooruPluginBindsToThisSdk()
    {
        string path = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "Danbooru"), "MeowChan.Plugin.Danbooru");
        AssemblyLoadContext context = new("danbooru-binding", isCollectible: true);
        try { Assert.Null(PluginSdkBinding.FindMissingSdkReference(context.LoadFromAssemblyPath(path), path)); }
        finally { context.Unload(); }
    }

    [Fact]
    public void AConstructorThatThisSdkNoLongerHasIsNamed()
    {
        using Scratch scratch = new();
        string? problem = Check(scratch, sdk => DefineConstructor(sdk, "MeowChan.PluginSdk.BooruSearchPage"),
            (il, member) => { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Newobj, (ConstructorInfo)member); });
        Assert.NotNull(problem);
        Assert.StartsWith("MissingMethodException: ", problem);
        Assert.Contains("MeowChan.PluginSdk.BooruSearchPage..ctor(System.String)", problem);
        Assert.DoesNotContain('\n', problem);
    }

    [Fact]
    public void ATypeThatThisSdkDoesNotDeclareIsNamed()
    {
        using Scratch scratch = new();
        string? problem = Check(scratch, sdk => DefineConstructor(sdk, "MeowChan.PluginSdk.RemovedInThisBuild"),
            (il, member) => { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Newobj, (ConstructorInfo)member); });
        Assert.NotNull(problem);
        Assert.StartsWith("TypeLoadException: ", problem);
        Assert.Contains("MeowChan.PluginSdk.RemovedInThisBuild", problem);
    }

    [Fact]
    public void OnlyBindingFailuresCountNotAPluginsOwnNativeLibraryFailures()
    {
        Assert.True(PluginSdkBinding.IsBindingFailure(new MissingMethodException("m")));
        Assert.True(PluginSdkBinding.IsBindingFailure(new MissingFieldException("f")));
        Assert.True(PluginSdkBinding.IsBindingFailure(new TypeLoadException("t")));
        Assert.False(PluginSdkBinding.IsBindingFailure(new DllNotFoundException("native")));
        Assert.False(PluginSdkBinding.IsBindingFailure(new EntryPointNotFoundException("native")));
        Assert.False(PluginSdkBinding.IsBindingFailure(new InvalidOperationException("plugin")));
    }

    [Fact]
    public void InMemoryPeReaderResolvesSdkBindingsWithoutReopeningTheAssemblyPath()
    {
        using Scratch scratch = new();
        string sdkPath = Path.Combine(scratch.Path, "old-sdk", "MeowChan.PluginSdk.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(sdkPath)!);
        PersistedAssemblyBuilder oldSdk = new(new AssemblyName(PluginSdkBinding.SdkAssemblyName), typeof(object).Assembly);
        DefineConstructor(oldSdk.DefineDynamicModule(PluginSdkBinding.SdkAssemblyName + ".dll"), "MeowChan.PluginSdk.BooruSearchPage");
        oldSdk.Save(sdkPath);

        AssemblyLoadContext oldContext = new("old-sdk-mem", isCollectible: true);
        AssemblyLoadContext pluginContext = new("stale-plugin-mem", isCollectible: true);
        try
        {
            Type oldType = oldContext.LoadFromAssemblyPath(sdkPath).GetExportedTypes().Single();
            string pluginPath = Path.Combine(scratch.Path, "InMemoryStalePlugin.dll");
            PersistedAssemblyBuilder plugin = new(new AssemblyName("InMemoryStalePlugin"), typeof(object).Assembly);
            TypeBuilder caller = plugin.DefineDynamicModule("InMemoryStalePlugin.dll").DefineType("InMemoryStalePlugin.Caller",
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            MethodBuilder method = caller.DefineMethod("Call", MethodAttributes.Public | MethodAttributes.Static, typeof(object), [typeof(string)]);
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Newobj, oldType.GetConstructor([typeof(string)])!);
            il.Emit(OpCodes.Ret);
            caller.CreateType();
            plugin.Save(pluginPath);

            byte[] bytes = File.ReadAllBytes(pluginPath);
            File.Delete(pluginPath);
            Assert.False(File.Exists(pluginPath));

            using MemoryStream peStream = new(bytes, writable: false);
            using PEReader pe = new(peStream, PEStreamOptions.LeaveOpen);
            peStream.Position = 0;
            Assembly loaded = pluginContext.LoadFromStream(peStream);
            string? problem = PluginSdkBinding.FindMissingSdkReference(loaded, pe);
            Assert.NotNull(problem);
            Assert.StartsWith("MissingMethodException: ", problem);
            Assert.Contains("MeowChan.PluginSdk.BooruSearchPage..ctor(System.String)", problem);
        }
        finally
        {
            pluginContext.Unload();
            oldContext.Unload();
        }
    }

    [Fact]
    public async Task VerifiedArtifactStampCacheReusesUnchangedFilesAndRejectsModifiedBytes()
    {
        using Scratch scratch = new();
        string assemblyPath = Path.Combine(scratch.Path, "plugin.dll");
        string resourcePath = Path.Combine(scratch.Path, "table.bin");
        byte[] assemblyBytes = [0x4d, 0x5a, 0x90, 0x00, 0x01];
        byte[] resourceBytes = [0x10, 0x20, 0x30, 0x40];
        await File.WriteAllBytesAsync(assemblyPath, assemblyBytes);
        await File.WriteAllBytesAsync(resourcePath, resourceBytes);

        string assemblyHash = Convert.ToHexStringLower(SHA256.HashData(assemblyBytes));
        string resourceHash = Convert.ToHexStringLower(SHA256.HashData(resourceBytes));
        PluginArtifact artifact = new("compile-stamp", "exec-stamp", assemblyPath, assemblyHash, "sdk", "compiler",
            [new PluginArtifactResource("table", "table.bin", resourceHash)], scratch.Path);

        Assert.False(ArtifactVerifier.HasCachedStampForTest(assemblyPath, assemblyHash));
        Dictionary<string, string> resolved = await ArtifactVerifier.VerifyAsync(artifact, CancellationToken.None);
        Assert.Equal(Path.GetFullPath(resourcePath), resolved["table"]);

        if (OperatingSystem.IsLinux())
        {
            Assert.True(ArtifactVerifier.HasCachedStampForTest(assemblyPath, assemblyHash));
            Assert.True(ArtifactVerifier.HasCachedStampForTest(resourcePath, resourceHash));
        }
        else if (OperatingSystem.IsWindows())
        {
            using var probe = File.OpenHandle(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (FileStamp.OfExclusive(probe, assemblyPath).Native)
            {
                Assert.True(ArtifactVerifier.HasCachedStampForTest(assemblyPath, assemblyHash));
                Assert.True(ArtifactVerifier.HasCachedStampForTest(assemblyPath.ToUpperInvariant(), assemblyHash));
                Assert.True(ArtifactVerifier.HasCachedStampForTest(resourcePath, resourceHash));
            }
        }

        // A second verification succeeds and preserves the resource map.
        Dictionary<string, string> second = await ArtifactVerifier.VerifyAsync(artifact, CancellationToken.None);
        Assert.Equal(resolved, second);

        // Mutating the assembly invalidates the native stamp and forces a re-hash that rejects the tampered bytes.
        DateTime written = File.GetLastWriteTimeUtc(assemblyPath);
        await File.WriteAllBytesAsync(assemblyPath, [0x4d, 0x5a, 0x90, 0x00, 0xff]);
        File.SetLastWriteTimeUtc(assemblyPath, written);
        Assert.False(ArtifactVerifier.HasCachedStampForTest(assemblyPath, assemblyHash));
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(
            () => ArtifactVerifier.VerifyAsync(artifact, CancellationToken.None));
        Assert.Equal("artifact", failure.Code);
    }

    [Fact]
    public void CompilerWireOpenReadSelectsSynchronousOrOverlappedWindowsOptions()
    {
        FileOptions syncOptions = CompilerWire.WindowsOpenReadOptions(asynchronous: false);
        FileOptions asyncOptions = CompilerWire.WindowsOpenReadOptions(asynchronous: true);
        Assert.Equal(FileOptions.SequentialScan, syncOptions);
        Assert.Equal(FileOptions.Asynchronous | FileOptions.SequentialScan, asyncOptions);
        Assert.False(syncOptions.HasFlag(FileOptions.Asynchronous));
        Assert.True(asyncOptions.HasFlag(FileOptions.Asynchronous));

        using Scratch scratch = new();
        string file = Path.Combine(scratch.Path, "probe.bin");
        File.WriteAllBytes(file, [1, 2, 3, 4]);
        using var syncHandle = CompilerWire.OpenRead(file, asynchronous: false);
        using var asyncHandle = CompilerWire.OpenRead(file, asynchronous: true);
        if (OperatingSystem.IsWindows())
        {
            Assert.False(syncHandle.IsAsync);
            Assert.True(asyncHandle.IsAsync);
        }
        byte[] read = new byte[4];
        Assert.Equal(4, RandomAccess.Read(syncHandle, read, 0));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, read);
    }

    [Fact]
    public void FileStampDistinguishesHighFileIdAndUsnChangeSequence()
    {
        FileStamp baseline = new(true, 0x1234, 42, 1024, 100, 0, 200, 0, InodeHigh: 7, ChangeSequence: 500);
        Assert.Equal(baseline, baseline with { });
        Assert.NotEqual(baseline, baseline with { InodeHigh = 8 });
        Assert.NotEqual(baseline, baseline with { ChangeSequence = 501 });
    }

    // An "older SDK" stand-in under the real assembly name declares one type with a (string) constructor; a stale
    // plugin built against it calls that constructor. Loaded next to the real SDK, the call no longer binds.
    private static string? Check(Scratch scratch, Func<ModuleBuilder, Type> declare, Action<ILGenerator, MemberInfo> call)
    {
        string sdkPath = Path.Combine(scratch.Path, "old-sdk", "MeowChan.PluginSdk.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(sdkPath)!);
        PersistedAssemblyBuilder oldSdk = new(new AssemblyName(PluginSdkBinding.SdkAssemblyName), typeof(object).Assembly);
        declare(oldSdk.DefineDynamicModule(PluginSdkBinding.SdkAssemblyName + ".dll"));
        oldSdk.Save(sdkPath);

        AssemblyLoadContext oldContext = new("old-sdk", isCollectible: true);
        AssemblyLoadContext pluginContext = new("stale-plugin", isCollectible: true);
        try
        {
            Type oldType = oldContext.LoadFromAssemblyPath(sdkPath).GetExportedTypes().Single();
            string pluginPath = Path.Combine(scratch.Path, "StalePlugin.dll");
            PersistedAssemblyBuilder plugin = new(new AssemblyName("StalePlugin"), typeof(object).Assembly);
            TypeBuilder caller = plugin.DefineDynamicModule("StalePlugin.dll").DefineType("StalePlugin.Caller",
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            MethodBuilder method = caller.DefineMethod("Call", MethodAttributes.Public | MethodAttributes.Static, typeof(object), [typeof(string)]);
            ILGenerator il = method.GetILGenerator();
            call(il, oldType.GetConstructor([typeof(string)])!);
            il.Emit(OpCodes.Ret);
            caller.CreateType();
            plugin.Save(pluginPath);

            // The stale plugin's SDK reference falls back to the default context, i.e. to the real, current SDK.
            Assert.NotNull(typeof(MeowChan.PluginSdk.BooruSearchPage).Assembly);
            return PluginSdkBinding.FindMissingSdkReference(pluginContext.LoadFromAssemblyPath(pluginPath), pluginPath);
        }
        finally
        {
            pluginContext.Unload();
            oldContext.Unload();
        }
    }

    private static Type DefineConstructor(ModuleBuilder module, string fullName)
    {
        TypeBuilder type = module.DefineType(fullName, TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class);
        ConstructorBuilder constructor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(string)]);
        ILGenerator il = constructor.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        il.Emit(OpCodes.Ret);
        return type.CreateType();
    }

    private sealed class Scratch : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "meowchan-sdk-binding-" + Guid.NewGuid().ToString("N"));
        public Scratch() => Directory.CreateDirectory(Path);
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
