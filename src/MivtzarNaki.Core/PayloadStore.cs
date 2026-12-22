using System.Text.Json;

namespace MivtzarNaki.Core;

public sealed class PayloadStore(string directory, IPayloadVerifier verifier, string name = PayloadStore.FullName, string pointer = "current.json")
{
    public const string FullName = "mpam-fe-x64.exe";
    public const string DeltaName = "mpam-d-x64.exe";
    private string Pointer => Path.Combine(directory, pointer);

    public async Task<Payload?> ReadAsync(CancellationToken token)
    {
        if (!File.Exists(Pointer)) return null;
        var record = JsonSerializer.Deserialize(await File.ReadAllTextAsync(Pointer, token), JsonModels.Default.PayloadRecord)
            ?? throw new InvalidDataException(Say("saved.damaged"));
        if (!Hashing.IsHash(record.Sha256)) throw new InvalidDataException(Say("saved.badId"));
        var path = Path.Combine(directory, record.Sha256, name);
        var payload = await verifier.VerifyAsync(path, token);
        if (!payload.Sha256.Equals(record.Sha256, StringComparison.OrdinalIgnoreCase) || payload.Size != record.Size || payload.Version.ToString() != record.Version)
            throw new InvalidDataException(Say("download.changed"));
        return payload with { Engine = record.Engine };
    }

    public async Task<Payload> CommitAsync(string candidate, Version? expectedVersion, CancellationToken token, Version? engine = null)
    {
        var payload = await verifier.VerifyAsync(candidate, token);
        if (expectedVersion is not null && payload.Version < expectedVersion) throw new InvalidDataException(Say("download.old"));
        Payload? previous = null;
        try { previous = await ReadAsync(token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or System.Security.Cryptography.CryptographicException) { /* Allow recovery from corrupt local data. */ }
        if (previous is not null && previous.Version > payload.Version) throw new InvalidDataException(Say("saved.older"));
        if (!Hashing.IsHash(payload.Sha256)) throw new InvalidDataException(Say("download.failed"));
        var destinationDirectory = Path.Combine(directory, payload.Sha256);
        Directory.CreateDirectory(destinationDirectory);
        var destination = Path.Combine(destinationDirectory, name);
        // Immutable content-addressed payloads + one pointer avoid mismatched payload/metadata after USB removal.
        File.Move(candidate, destination, true);
        var record = new PayloadRecord(payload.Version.ToString(), payload.Size, payload.Sha256, engine?.ToString());
        var temp = Pointer + ".new";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(record, JsonModels.Default.PayloadRecord), token);
        token.ThrowIfCancellationRequested();
        File.Move(temp, Pointer, true);
        // Retain current and previous payload; remove only our exact content-addressed files.
        foreach (var oldDirectory in Directory.EnumerateDirectories(directory))
        {
            var hash = Path.GetFileName(oldDirectory);
            if (!Hashing.IsHash(hash) || hash.Equals(payload.Sha256, StringComparison.OrdinalIgnoreCase) || hash.Equals(previous?.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if ((File.GetAttributes(oldDirectory) & FileAttributes.ReparsePoint) != 0) continue;
                File.Delete(Path.Combine(oldDirectory, name));
                if (!Directory.EnumerateFileSystemEntries(oldDirectory).Any()) Directory.Delete(oldDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        }
        return payload with { Path = destination, Engine = record.Engine };
    }
}
