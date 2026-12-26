using System.Security.Cryptography;
using System.Text.Json;
using SecureVideo;
using SecureVideo.Server;

if (args is ["--check-creator"])
{
    Console.WriteLine(new Vault().Use(state => state.Users.TryGetValue(Protocol.Account("刘建锋"), out var user) &&
        user.IsAdministrator && user.Enabled && (user.IsProgrammer ||
        user.CreatedBy is null && state.Users.Values.All(other => !other.IsProgrammer))));
    return;
}

var directory = Directory.CreateTempSubdirectory("secure-video-offline-");
Environment.SetEnvironmentVariable("SVIDEO_VAULT", directory.FullName);
try
{
    var vault = new Vault();
    vault.Initialize();
    byte[] salt = RandomNumberGenerator.GetBytes(16);
    vault.Use(state =>
    {
        state.Users.Add(Protocol.Account("刘建锋"), new(Guid.NewGuid(), salt, Protocol.Password("xyz", salt),
            DateTimeOffset.UtcNow.AddDays(10), 1, true, [], [], IsAdministrator: true));
        return true;
    }, write: true);
    var manager = new OfflineAdministrator();
    var programmer = manager.Login("刘建锋", "xyz");
    Assert(programmer.IsProgrammer && manager.Login("刘建锋", "xyz").IsProgrammer, "creator role migration");
    manager.Create(programmer.Id, "adminA", "xyz", true);
    manager.Create(programmer.Id, "adminB", "xyz", true);
    var adminA = manager.Login("adminA", "xyz");
    var adminB = manager.Login("adminB", "xyz");
    Reject<UnauthorizedAccessException>(() => manager.Create(adminA.Id, "third-admin", "xyz", true));
    manager.Create(adminA.Id, "memberA", "xyz", false);
    manager.Create(adminB.Id, "memberB", "xyz", false);
    Assert(manager.Accounts(adminA.Id).Select(user => user.Account).SequenceEqual(["MEMBERA"]), "administrator scope");
    Assert(manager.Accounts(programmer.Id).Length == 4, "programmer account scope");
    Reject<UnauthorizedAccessException>(() => manager.Login("memberA", "xyz"));
    Reject<UnauthorizedAccessException>(() => manager.SetEnabled(adminA.Id, "memberB", false));

    byte[] key = RandomNumberGenerator.GetBytes(32);
    byte[] plain = RandomNumberGenerator.GetBytes(64);
    Guid id = Guid.NewGuid();
    string staging = Path.Combine(directory.FullName, "staged.partial");
    string videoPath = Path.Combine(directory.FullName, "test.svideo");
    using (var destination = File.Create(staging))
        EncryptedVideoWriter.Write(new MemoryStream(plain), destination, id, VideoFormat.Mp4, key);
    manager.CommitVideo(adminA.Id, id, key, staging, videoPath);
    Reject<UnauthorizedAccessException>(() => manager.Open(adminB.Id, id));
    Assert(manager.Open(programmer.Id, id).Key.SequenceEqual(key), "programmer can decrypt registered video");

    using var config = JsonDocument.Parse(Admin.PlayerConfiguration(vault, "http://127.0.0.1"));
    string publicKey = config.RootElement.GetProperty("SigningPublicKey").GetString()!;
    using var signer = RSA.Create();
    signer.ImportFromPem(publicKey);
    using var device = RSA.Create(2048);
    using var otherDevice = RSA.Create(2048);
    RSA CopyDevice(RSA source)
    {
        var copy = RSA.Create();
        copy.ImportParameters(source.ExportParameters(true));
        return copy;
    }
    using var request = OfflineLicense.OpenDeviceRequest(new MemoryStream(device.ExportSubjectPublicKeyInfo()));
    Reject<UnauthorizedAccessException>(() => manager.Issue(adminA.Id, "memberB", [id], 1, publicKey, request));
    Reject<UnauthorizedAccessException>(() => manager.Issue(adminB.Id, "memberB", [id], 1, publicKey, request));
    byte[] license = manager.Issue(adminA.Id, "memberA", [id], 1, publicKey, request);
    var goodStore = new OfflineLicenseStore(Path.Combine(directory.FullName, "good"), publicKey, () => CopyDevice(device));
    var otherStore = new OfflineLicenseStore(Path.Combine(directory.FullName, "other"), publicKey, () => CopyDevice(otherDevice));
    Reject<InvalidDataException>(() => otherStore.Import(new MemoryStream(license)));
    var permission = goodStore.Import(new MemoryStream(license));
    Assert(permission.Member == "MEMBERA" && permission.Expires - permission.Issued == TimeSpan.FromDays(1), "member and expiry");
    Reject<InvalidDataException>(() => OfflineLicense.Verify(license, signer, permission.Expires));
    var signed = JsonSerializer.Deserialize<SignedGrant>(license)!;
    signed.Signature[0] ^= 1;
    Reject<CryptographicException>(() => goodStore.Import(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(signed))));
    Reject<InvalidOperationException>(() => goodStore.Open(Guid.NewGuid()));
    var (opened, _, author) = goodStore.Open(id);
    Assert(author == "ADMINA", "signed author");
    using (var input = File.OpenRead(videoPath))
    using (var reader = new EncryptedVideoReader(input, opened, id))
    {
        byte[] output = new byte[plain.Length];
        reader.ReadExactly(output);
        Assert(output.SequenceEqual(plain), "offline decrypt round trip");
    }
    manager.SetEnabled(programmer.Id, "memberA", false);
    Reject<UnauthorizedAccessException>(() => manager.Issue(adminA.Id, "memberA", [id], 1, publicKey, request));
    _ = goodStore.Open(id);
    Assert(!goodStore.PlaybackPassword.IsConfigured, "existing imports work without a local password");
    Reject<ArgumentException>(() => goodStore.PlaybackPassword.Change(null, "ab", "ab"));
    Reject<ArgumentException>(() => goodStore.PlaybackPassword.Change(null, "abc", "xyz"));
    goodStore.PlaybackPassword.Change(null, "abc", "abc");
    Reject<PlaybackPasswordRequiredException>(() => goodStore.Open(id));
    Reject<UnauthorizedAccessException>(() => goodStore.PlaybackPassword.Change("bad", "new", "new"));
    Assert(goodStore.Open(id, "abc").Key.SequenceEqual(key), "first playback password");
    goodStore.PlaybackPassword.Change("abc", "new", "new");
    var reopenedStore = new OfflineLicenseStore(Path.Combine(directory.FullName, "good"), publicKey, () => CopyDevice(device));
    Reject<UnauthorizedAccessException>(() => reopenedStore.Open(id, "abc"));
    Assert(reopenedStore.Open(id, "new").Key.SequenceEqual(key), "new password works with existing license after restart");
    Console.WriteLine("Offline playback password setup, change, rejection and persistence passed.");
    Console.WriteLine("Offline role boundaries, device binding, signed attribution, expiry, tampering and playback decryption passed.");
}
finally { directory.Delete(recursive: true); }

static void Assert(bool condition, string test)
{
    if (!condition) throw new InvalidOperationException(test);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected rejection: " + typeof(T).Name);
}
