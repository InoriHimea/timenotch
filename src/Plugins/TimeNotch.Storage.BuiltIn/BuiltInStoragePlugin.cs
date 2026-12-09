// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Storage.BuiltIn;

public sealed class BuiltInStoragePlugin(ISecretProtector? secretProtector = null) : ITimeNotchPlugin
{
    public BuiltInStoragePlugin()
        : this(null)
    {
    }

    public PluginManifest Manifest { get; } = new()
    {
        Id = "storage.builtin",
        Name = "Built-in Local / NFS / SMB Storage Backends",
        Version = "1.0.0",
        Axes = [PluginExtensionAxis.StorageBackend],
        Description = "Provides Local, NFS, and SMB/CIFS media mount backends, AES-GCM credential encryption, and cross-host path prefix remapping."
    };

    public void Register(IPluginRegistrar registrar)
    {
        var protector = secretProtector ?? new AesGcmSecretProtector();
        registrar.RegisterStorageBackend(new FileSystemMountStorageBackend(StorageKind.Local, "storage.local", protector));
        registrar.RegisterStorageBackend(new FileSystemMountStorageBackend(StorageKind.Nfs, "storage.nfs", protector));
        registrar.RegisterStorageBackend(new FileSystemMountStorageBackend(StorageKind.Smb, "storage.smb", protector));
    }
}

public sealed class AesGcmSecretProtector : ISecretProtector
{
    private const string Prefix = "enc:v1:";
    private readonly byte[] _key;

    public AesGcmSecretProtector(string? keyFilePath = null)
    {
        var envKey = Environment.GetEnvironmentVariable("TIMENOTCH_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            _key = SHA256.HashData(Encoding.UTF8.GetBytes(envKey));
            return;
        }

        var effectivePath = keyFilePath ?? Path.Combine("data", ".master.key");
        if (File.Exists(effectivePath))
        {
            _key = Convert.FromBase64String(File.ReadAllText(effectivePath).Trim());
            return;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(effectivePath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(effectivePath, Convert.ToBase64String(_key));
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(effectivePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception)
            {
                // Best effort on filesystems that do not support POSIX permissions.
            }
        }
    }

    public AesGcmSecretProtector(byte[] raw32ByteKey)
    {
        if (raw32ByteKey.Length != 32)
        {
            throw new ArgumentException("Master key must be 32 bytes.", nameof(raw32ByteKey));
        }

        _key = [.. raw32ByteKey];
    }

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext) || plaintext.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return plaintext;
        }

        var nonce = RandomNumberGenerator.GetBytes(12);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var combined = new byte[12 + 16 + cipherBytes.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, 12);
        Buffer.BlockCopy(tag, 0, combined, 12, 16);
        Buffer.BlockCopy(cipherBytes, 0, combined, 28, cipherBytes.Length);
        return Prefix + Convert.ToBase64String(combined);
    }

    public string Unprotect(string protectedPayload)
    {
        if (string.IsNullOrEmpty(protectedPayload) || !protectedPayload.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return protectedPayload;
        }

        var combined = Convert.FromBase64String(protectedPayload[Prefix.Length..]);
        var nonce = combined.AsSpan(0, 12);
        var tag = combined.AsSpan(12, 16);
        var cipher = combined.AsSpan(28);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }
}

public sealed class BidirectionalPathRemapper : IPathRemapper
{
    public string MapHubToTarget(string hubPath, StorageMountConfig mount, string targetConnectorId)
    {
        var normalizedHub = NormalizeSlashes(hubPath);

        var rule = mount.PathMappings.FirstOrDefault(m =>
                       string.Equals(m.TargetKey, targetConnectorId, StringComparison.OrdinalIgnoreCase) &&
                       StartsWithPathPrefix(normalizedHub, NormalizeSlashes(m.HubPrefix)))
                   ?? mount.PathMappings.FirstOrDefault(m =>
                       m.TargetKey == "*" &&
                       StartsWithPathPrefix(normalizedHub, NormalizeSlashes(m.HubPrefix)));

        if (rule is null)
        {
            return hubPath;
        }

        var fromPrefix = NormalizeSlashes(rule.HubPrefix).TrimEnd('/');
        var toPrefix = NormalizeSlashes(rule.TargetPrefix).TrimEnd('/');
        var suffix = normalizedHub[fromPrefix.Length..];
        var remapped = toPrefix + suffix;

        // Preserve UNC backslashes if TargetPrefix is Windows UNC
        return rule.TargetPrefix.StartsWith(@"\\", StringComparison.Ordinal)
            ? remapped.Replace('/', '\\')
            : remapped;
    }

    public string MapTargetToHub(string targetPath, IEnumerable<StorageMountConfig> mounts, string targetConnectorId)
    {
        var normalizedTarget = NormalizeSlashes(targetPath);

        foreach (var mount in mounts)
        {
            var rule = mount.PathMappings.FirstOrDefault(m =>
                           string.Equals(m.TargetKey, targetConnectorId, StringComparison.OrdinalIgnoreCase) &&
                           StartsWithPathPrefix(normalizedTarget, NormalizeSlashes(m.TargetPrefix)))
                       ?? mount.PathMappings.FirstOrDefault(m =>
                           m.TargetKey == "*" &&
                           StartsWithPathPrefix(normalizedTarget, NormalizeSlashes(m.TargetPrefix)));

            if (rule is not null)
            {
                var fromPrefix = NormalizeSlashes(rule.TargetPrefix).TrimEnd('/');
                var toPrefix = NormalizeSlashes(rule.HubPrefix).TrimEnd('/');
                return toPrefix + normalizedTarget[fromPrefix.Length..];
            }
        }

        return targetPath;
    }

    private static string NormalizeSlashes(string p) => p.Replace('\\', '/');

    private static bool StartsWithPathPrefix(string fullPath, string prefix)
    {
        var cleanPrefix = prefix.TrimEnd('/');
        if (!fullPath.StartsWith(cleanPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return fullPath.Length == cleanPrefix.Length || fullPath[cleanPrefix.Length] == '/';
    }
}

public sealed class FileSystemMountStorageBackend(
    StorageKind kind,
    string pluginId,
    ISecretProtector secretProtector) : IStorageBackend
{
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts", ".webm", ".mov", ".wmv"
    };

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "@eaDir", "#recycle", ".Trash", ".Spotlight-V100", "extrafanart", "extrathumbs", "trailers"
    };

    public string PluginId => pluginId;
    public StorageKind SupportedKind => kind;

    public async Task<StorageHealthResult> EnsureMountedAndHealthyAsync(StorageMountConfig mount, CancellationToken ct = default)
    {
        if (Directory.Exists(mount.LocalMountPath) && Directory.EnumerateFileSystemEntries(mount.LocalMountPath).Any())
        {
            var drive = TryGetFreeBytes(mount.LocalMountPath);
            return new StorageHealthResult(true, $"Mount ready at {mount.LocalMountPath}", drive);
        }

        if (kind == StorageKind.Local)
        {
            if (Directory.Exists(mount.LocalMountPath))
            {
                return new StorageHealthResult(true, $"Empty local directory ready at {mount.LocalMountPath}", TryGetFreeBytes(mount.LocalMountPath));
            }

            return new StorageHealthResult(false, $"Local path does not exist: {mount.LocalMountPath}");
        }

        // For NFS / SMB in containerized Linux environments: if not pre-mounted by host (e.g. Unraid Unassigned Devices),
        // attempt non-interactive mount when SourceUriOrUnc is configured and OS is Linux.
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(mount.SourceUriOrUnc))
        {
            Directory.CreateDirectory(mount.LocalMountPath);
            var mounted = await TryLinuxNetworkMountAsync(mount, ct);
            if (mounted.Healthy)
            {
                return mounted;
            }
        }

        return Directory.Exists(mount.LocalMountPath)
            ? new StorageHealthResult(true, $"Directory present at {mount.LocalMountPath} (host-managed mount)", TryGetFreeBytes(mount.LocalMountPath))
            : new StorageHealthResult(false, $"Mount path unavailable: {mount.LocalMountPath}");
    }

    public Task<IReadOnlyList<StorageFileEntry>> EnumerateMediaFilesAsync(StorageMountConfig mount, CancellationToken ct = default)
    {
        var results = new List<StorageFileEntry>();
        if (!Directory.Exists(mount.LocalMountPath))
        {
            return Task.FromResult<IReadOnlyList<StorageFileEntry>>(results);
        }

        var root = Path.GetFullPath(mount.LocalMountPath);
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var currentDir = stack.Pop();

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir);
            }
            catch
            {
                continue;
            }

            foreach (var sub in subDirs)
            {
                var dirName = Path.GetFileName(sub);
                if (!dirName.StartsWith('.') && !IgnoredDirectories.Contains(dirName))
                {
                    stack.Push(sub);
                }
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                var ext = Path.GetExtension(file);
                if (!MediaExtensions.Contains(ext))
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(file);
                if (fileName.EndsWith("-trailer", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("sample", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var info = new FileInfo(file);
                var rel = Path.GetRelativePath(root, info.FullName).Replace('\\', '/');
                results.Add(new StorageFileEntry(
                    info.FullName,
                    rel,
                    info.Length,
                    new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
        }

        return Task.FromResult<IReadOnlyList<StorageFileEntry>>(
            [.. results.OrderBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)]);
    }

    public Task<Stream> OpenReadAsync(StorageMountConfig mount, string fullOrRelativePath, CancellationToken ct = default)
    {
        var path = Path.IsPathRooted(fullOrRelativePath)
            ? fullOrRelativePath
            : Path.Combine(mount.LocalMountPath, fullOrRelativePath);
        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Task.FromResult(stream);
    }

    public async Task WriteTextFileAtomicAsync(StorageMountConfig mount, string fullPath, string content, CancellationToken ct = default)
    {
        if (mount.ReadOnly)
        {
            throw new InvalidOperationException($"Mount '{mount.Name}' is configured as read-only.");
        }

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{fullPath}.tnotch.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tmpPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
        File.Move(tmpPath, fullPath, overwrite: true);
    }

    public Task DeleteFileIfExistsAsync(StorageMountConfig mount, string fullPath, CancellationToken ct = default)
    {
        if (mount.ReadOnly)
        {
            throw new InvalidOperationException($"Mount '{mount.Name}' is configured as read-only.");
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        return Task.CompletedTask;
    }

    private async Task<StorageHealthResult> TryLinuxNetworkMountAsync(StorageMountConfig mount, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("mount")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };

            if (kind == StorageKind.Nfs)
            {
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add("nfs");
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add(mount.ReadOnly ? "ro,nolock,soft,timeo=50" : "rw,nolock,soft,timeo=50");
                psi.ArgumentList.Add(mount.SourceUriOrUnc!);
                psi.ArgumentList.Add(mount.LocalMountPath);
            }
            else if (kind == StorageKind.Smb)
            {
                var creds = string.IsNullOrWhiteSpace(mount.EncryptedCredentials)
                    ? "guest"
                    : secretProtector.Unprotect(mount.EncryptedCredentials);
                var mode = mount.ReadOnly ? "ro" : "rw";
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add("cifs");
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add($"{mode},iocharset=utf8,{creds}");
                psi.ArgumentList.Add(mount.SourceUriOrUnc!);
                psi.ArgumentList.Add(mount.LocalMountPath);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new StorageHealthResult(false, "Unable to spawn mount process.");
            }

            await proc.WaitForExitAsync(ct);
            return proc.ExitCode == 0
                ? new StorageHealthResult(true, $"Mounted {kind} share at {mount.LocalMountPath}", TryGetFreeBytes(mount.LocalMountPath))
                : new StorageHealthResult(false, $"Mount exited with code {proc.ExitCode}");
        }
        catch (Exception ex)
        {
            return new StorageHealthResult(false, $"Network mount check failed: {ex.Message}");
        }
    }

    private static long? TryGetFreeBytes(string path)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace;
        }
        catch
        {
            return null;
        }
    }
}
