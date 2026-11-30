using System.Security.Cryptography;
using System.Text;
using Alondra1.Core.Cloud;

namespace Alondra1.Persistence;

/// <summary>
/// This device's copy of an account's shared lists (shared lists spec V2.1 §3.5), encrypted for the Windows user with
/// DPAPI like the app's other secrets: one file per account under shared-lists, named by a hash of the account id.
/// </summary>
public sealed class DpapiSharedListsCache : ISharedListsCacheStore
{
    // A dev build uses different entropy, so it never reads the prod app's copy of the same Windows user.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(Alondra1.Core.BuildEnvironment.IsDev ? "alondra1-dev-shared-v1" : "alondra1-shared-v1");
    private readonly string _directory;

    public DpapiSharedListsCache(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    private string FilePath(string accountId) =>
        Path.Combine(_directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(accountId)))[..32] + ".bin");

    public Task<string?> LoadAsync(string accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = FilePath(accountId);
        if (!File.Exists(path))
            return Task.FromResult<string?>(null);
        try
        {
            return Task.FromResult<string?>(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser)));
        }
        catch (CryptographicException)
        {
            return Task.FromResult<string?>(null); // another Windows user's or a damaged file: fetched again from the server
        }
    }

    public Task SaveAsync(string accountId, string document, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = FilePath(accountId);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, ProtectedData.Protect(Encoding.UTF8.GetBytes(document), Entropy, DataProtectionScope.CurrentUser));
        File.Move(temporary, path, overwrite: true);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = FilePath(accountId);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }
}
