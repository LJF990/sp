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
    var local = manager.LoginLocal(" membera ", "xyz")!;
    Assert(local.Name == "MEMBERA" && !local.IsAdministrator, "new member can log in by name without saved history");
    Reject<UnauthorizedAccessException>(() => manager.LoginLocal("memberA", "wrong"));
    Assert(manager.LoginLocal("missing-account", "xyz") == null, "unregistered account requires an offline code");
    Assert(manager.OpenLocalMember(local, id) == null, "local member login grants no video access by itself");
    vault.Use(state =>
    {
        state.Users["MEMBERA"].Media.Add(id);
        return true;
    }, write: true);
    Assert(manager.OpenLocalMember(local, id)?.Key.SequenceEqual(key) == true, "local member can play assigned video");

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
    Assert(otherStore.RestoreLast() == null, "no grant on fresh install");
    Reject<InvalidDataException>(() => otherStore.Import(new MemoryStream(license)));
    var permission = goodStore.Import(new MemoryStream(license));
    var restored = new OfflineLicenseStore(Path.Combine(directory.FullName, "good"), publicKey, () => CopyDevice(device));
    Assert(restored.RestoreLast()?.Id == permission.Id, "restart restores validated private copy");
    File.WriteAllText(Path.Combine(directory.FullName, "good", "broken.svlicense"), "not a signed grant");
    File.WriteAllBytes(Path.Combine(directory.FullName, "good", "foreign.svlicense"),
        manager.Issue(adminA.Id, "memberA", [id], 1, publicKey, otherDevice));
    vault.Use(state =>
    {
        using var testSigner = RSA.Create();
        testSigner.ImportPkcs8PrivateKey(state.SigningKey, out _);
        File.WriteAllBytes(Path.Combine(directory.FullName, "good", "expired.svlicense"),
            OfflineLicense.Issue(new() { [id] = new(key, "ADMINA") }, "MEMBERA", 1, testSigner, device, DateTimeOffset.UtcNow.AddDays(-2)));
        return true;
    });
    Assert(restored.RestoreLast()?.Id == permission.Id, "ignore foreign, expired and invalid files");
    Assert(permission.Member == "MEMBERA" && permission.Expires - permission.Issued == TimeSpan.FromDays(1), "member and expiry");
    Reject<InvalidDataException>(() => OfflineLicense.Verify(license, signer, permission.Expires));
    var signed = JsonSerializer.Deserialize<SignedGrant>(license)!;
    signed.Signature[0] ^= 1;
    Reject<CryptographicException>(() => goodStore.Import(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(signed))));
    Reject<InvalidOperationException>(() => goodStore.Open(Guid.NewGuid()));
    Assert(goodStore.OpenForLocalMember(id, "MEMBERA", null).Key.SequenceEqual(key), "matching local member grant");
    Reject<InvalidOperationException>(() => goodStore.OpenForLocalMember(id, "MEMBERB", null));
    var (opened, _, author) = goodStore.Open(id);
    Assert(author == "ADMINA", "signed author");
    using (var input = File.OpenRead(videoPath))
    using (var reader = new EncryptedVideoReader(input, opened, id))
    {
        byte[] output = new byte[plain.Length];
        reader.ReadExactly(output);
        Assert(output.SequenceEqual(plain), "offline decrypt round trip");
    }
    var permanent = manager.Issue(adminA.Id, "memberA", [id], 0, publicKey, request);
    var lastGrant = restored.Import(new MemoryStream(permanent));
    var lastFile = Path.Combine(directory.FullName, "good", lastGrant.Id.ToString("N") + ".svlicense");
    File.SetLastWriteTimeUtc(lastFile, DateTime.UtcNow.AddDays(-3));
    Reject<InvalidDataException>(() => restored.Import(new MemoryStream("not a license"u8.ToArray())));
    Assert(goodStore.RestoreLast()?.Id == lastGrant.Id, "last successful import survives failed import and clock changes");
    File.WriteAllText(lastFile, "broken copy");
    Assert(goodStore.RestoreLast()?.Id == permission.Id, "fallback after latest copy is corrupted");
    File.Delete(Path.Combine(directory.FullName, "good", "last-import.dat"));
    Assert(goodStore.RestoreLast()?.Id == permission.Id, "restore pre-upgrade grants without an index");
    Assert(OfflineLicense.Verify(permanent, signer, DateTimeOffset.UtcNow.AddYears(20)).Expires ==
        DateTimeOffset.MaxValue, "permanent device grant");
    var cutoff = DateTimeOffset.Now.Date.AddDays(3);
    var fixedFile = manager.Issue(adminA.Id, "memberA", [id], 0, publicKey, request, cutoff);
    Reject<InvalidDataException>(() => OfflineLicense.Verify(fixedFile, signer, cutoff));
    Reject<ArgumentException>(() => manager.Issue(adminA.Id, "memberA", [id], -1, publicKey, request));
    Reject<UnauthorizedAccessException>(() => manager.IssueAccount(adminB.Id, "memberB", [id], 3, null, publicKey));
    Reject<UnauthorizedAccessException>(() => manager.IssueAccount(adminB.Id, "memberA", null, 3, null, publicKey));
    var allCode = manager.IssueAccount(adminA.Id, "memberA", null, 30, null, publicKey);
    var forever = manager.IssueAccount(adminA.Id, "memberA", [id], 0, null, publicKey);
    var fixedCode = manager.IssueAccount(adminA.Id, "memberA", [id], 0, cutoff, publicKey);
    var today = DateTimeOffset.Now;
    var now = today;
    var location = Path.Combine(directory.FullName, "accounts");
    var accounts = new OfflineAccountStore(location, publicKey, () => CopyDevice(device), () => now);
    Reject<UnauthorizedAccessException>(() => manager.IssueAccount(adminA.Id, "adminB", null, 3, null, publicKey));
    var selfCode = manager.IssueAccount(adminA.Id, null, [id], 3, null, publicKey);
    var phone = new OfflineAccountStore(Path.Combine(directory.FullName, "phone"), publicKey, () => CopyDevice(device));
    using (var self = phone.Login("\uFEFF" + selfCode.Insert(82, "\r\n\u200B"), "xyz", true))
        Assert(self.Name == "ADMINA" && self.Open(id).Key.SequenceEqual(key), "personal mobile playback");
    using (var self = phone.Login("adminA", "xyz"))
    {
        Assert(self.Name == "ADMINA", "remembered short name");
        Reject<UnauthorizedAccessException>(() => goodStore.Open(Guid.NewGuid(), member: self));
    }
    Reject<UnauthorizedAccessException>(() => phone.Login("adminA", "wrong"));
    Reject<UnauthorizedAccessException>(() => accounts.Login(allCode, "wrong"));
    Reject<InvalidDataException>(() => accounts.Login(allCode[..90] + (allCode[90] == 'A' ? "B" : "A") + allCode[91..], "xyz"));
    using (var fixedLogin = accounts.Login(fixedCode, "xyz"))
    {
        Assert(fixedLogin.Expires == cutoff, "fixed cutoff");
        using var text = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("\uFEFF" + fixedLogin.ExportForPhone().Insert(84, "\r\n")));
        using var restoredOnPhone = phone.Login(OfflineAccountStore.ReadTextCode(text), "xyz");
        Assert(restoredOnPhone.Expires == fixedLogin.Expires && restoredOnPhone.Open(id).Key.SequenceEqual(key),
            "TXT export/import preserves signed deadline and video scope on a different device");
        now = cutoff;
        Reject<InvalidOperationException>(fixedLogin.CheckDate);
        Reject<InvalidOperationException>(() => fixedLogin.ExportForPhone());
    }
    Reject<InvalidDataException>(() => OfflineAccountStore.ReadTextCode(new MemoryStream("not an account"u8.ToArray())));
    now = today.AddDays(5);
    using (var login = accounts.Login(allCode, "xyz", true))
    {
        Assert(login.Remaining == "剩余 30 天" && login.Name == "MEMBERA", "first login begins term");
        Reject<InvalidOperationException>(() => login.ExportForPhone());
        Assert(goodStore.Open(id, member: login).Key.SequenceEqual(key), "legacy access from library");
        Guid future = Guid.NewGuid();
        var next = manager.CreateVideoKey(adminA.Id, future);
        string futureStaging = Path.Combine(directory.FullName, "future.partial");
        string futurePath = Path.Combine(directory.FullName, "future.svideo");
        using (var output = File.Create(futureStaging))
            EncryptedVideoWriter.Write(new MemoryStream(plain), output, future, VideoFormat.Mp4, next);
        manager.CommitVideo(adminA.Id, future, next, futureStaging, futurePath);
        var futureAccess = goodStore.Open(future, member: login);
        try
        {
            using var input = File.OpenRead(futurePath);
            using var reader = new EncryptedVideoReader(input, futureAccess.Key, future);
            byte[] decoded = new byte[plain.Length];
            reader.ReadExactly(decoded);
            Assert(decoded.SequenceEqual(plain) && futureAccess.Expires == login.Expires,
                "existing library account plays newly encrypted video until its original expiry");
        }
        finally { CryptographicOperations.ZeroMemory(futureAccess.Key); }
        using (var selectedOnly = accounts.Login(forever, "xyz"))
            Reject<UnauthorizedAccessException>(() => goodStore.Open(future, member: selectedOnly));
        Assert(!login.Open(future).Key.SequenceEqual(manager.CreateVideoKey(adminB.Id, future)), "isolated libraries");
        now = today.AddDays(15);
        login.CheckDate();
        Assert(login.Remaining == "剩余 20 天", "calendar days");
    }
    var reopened = new OfflineAccountStore(location, publicKey, () => CopyDevice(device), () => now);
    var remembered = reopened.GetRememberedAccounts().Single();
    Assert(remembered.Name == "MEMBERA" && remembered.Account == allCode, "account available after restart");
    Reject<UnauthorizedAccessException>(() => reopened.Login(remembered.Account, "wrong", true));
    using (var relogged = reopened.Login(remembered.Account, "xyz", true))
        Assert(relogged.Remaining == "剩余 20 天", "password login keeps activation date");
    var ownVideo = Guid.NewGuid();
    var ownKey = RandomNumberGenerator.GetBytes(32);
    var assignedVideo = Guid.NewGuid();
    var assignedKey = RandomNumberGenerator.GetBytes(32);
    var unrelated = Guid.NewGuid();
    var videoEnd = now.AddHours(12);
    vault.Use(state =>
    {
        state.Media.Add(ownVideo, ownKey.ToArray());
        state.MediaOwners.Add(ownVideo, local.Id);
        state.Media.Add(assignedVideo, assignedKey.ToArray());
        state.MediaOwners.Add(assignedVideo, adminB.Id);
        state.Media.Add(unrelated, RandomNumberGenerator.GetBytes(32));
        state.MediaOwners.Add(unrelated, adminB.Id);
        var user = state.Users["MEMBERA"];
        user.Media.Add(assignedVideo);
        state.Users["MEMBERA"] = user with { MediaExpirations = new() { [assignedVideo] = videoEnd } };
        return true;
    }, write: true);
    Assert(manager.FindIssuedAccount(local) == fixedCode, "member can retrieve their most recently issued account from the local vault");
    using (var windows = accounts.Login(allCode, "xyz"))
    {
        var exported = manager.IssueMemberPhoneAccount(local, windows, null, publicKey);
        var phoneNow = now;
        var independentPhone = new OfflineAccountStore(Path.Combine(directory.FullName, "member-phone"), publicKey,
            () => CopyDevice(otherDevice), () => phoneNow);
        using var txt = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(exported.Code));
        using var mobile = independentPhone.Login(OfflineAccountStore.ReadTextCode(txt), "xyz");
        Assert(mobile.Expires == windows.Expires && mobile.Remaining == "剩余 20 天", "mobile uses remaining Windows term");
        Assert(mobile.Open(ownVideo).Key.SequenceEqual(ownKey), "mobile can play member-owned video");
        var assigned = mobile.Open(assignedVideo);
        Assert(assigned.Key.SequenceEqual(assignedKey) && assigned.Expires == videoEnd, "mobile preserves assigned video expiry");
        Assert(!mobile.Open(unrelated).Key.SequenceEqual(manager.Open(adminB.Id, unrelated).Key), "mobile cannot decrypt unrelated video");
        phoneNow = videoEnd;
        Reject<UnauthorizedAccessException>(() => mobile.Open(assignedVideo));
        phoneNow = mobile.Expires;
        Reject<InvalidOperationException>(() => mobile.CheckDate());
    }
    using (var localOnly = phone.Login(manager.IssueMemberPhoneAccount(local, null, null, publicKey).Code, "xyz"))
    {
        Assert(localOnly.Open(ownVideo).Key.SequenceEqual(ownKey), "short-name member can generate a phone account");
        Reject<UnauthorizedAccessException>(() => localOnly.Open(unrelated));
    }
    var otherCode = manager.IssueAccount(adminB.Id, "memberB", null, 0, null, publicKey);
    using (accounts.Login(otherCode, "xyz", true)) { }
    Assert(reopened.GetRememberedAccounts().Select(a => a.Name).SequenceEqual(["MEMBERB", "MEMBERA"]), "recent account order");
    using (accounts.Login(allCode, "xyz", true)) { }
    Assert(reopened.GetRememberedAccounts().Select(a => a.Name).SequenceEqual(["MEMBERA", "MEMBERB"]), "no duplicate after login");
    reopened.HideRememberedAccount("MEMBERA");
    Assert(accounts.GetRememberedAccounts().Select(a => a.Name).SequenceEqual(["MEMBERB"]), "removed row stays hidden across store instances");
    using (var manual = accounts.Login("membera", "xyz"))
        Assert(manual.Remaining == "剩余 20 天", "manual login after removal keeps the original activation date");
    Assert(accounts.GetRememberedAccounts().Count == 1, "manual login leaves the row hidden when unchecked");
    using (accounts.Login("membera", "xyz", true)) { }
    Assert(reopened.GetRememberedAccounts().First().Name == "MEMBERA", "successful remembered manual login becomes default");
    reopened.RememberAdministrator("adminA");
    Assert(reopened.GetRememberedAccounts().First() is { Account: "ADMINA", IsAdministrator: true }, "administrator name only");
    Assert(!File.Exists(Path.Combine(location, "member.saved")), "no automatic login credential");
    var migrationPath = Path.Combine(directory.FullName, "old-account");
    Directory.CreateDirectory(migrationPath);
    byte[] encodedCode = Convert.FromBase64String(allCode[4..]);
    byte[] verifier = Protocol.Password("xyz", encodedCode[4..20]);
    byte[] material = HKDF.DeriveKey(HashAlgorithmName.SHA256, verifier, 64, encodedCode[20..36],
        "SecureVideo/account/v1"u8.ToArray());
    string oldPath = Path.Combine(migrationPath, "member.saved");
    try
    {
        File.WriteAllBytes(oldPath, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Code = allCode,
            Wrapped = device.Encrypt(material, RSAEncryptionPadding.OaepSHA256)
        }));
    }
    finally { CryptographicOperations.ZeroMemory(verifier); CryptographicOperations.ZeroMemory(material); }
    var migration = new OfflineAccountStore(migrationPath, publicKey, () => CopyDevice(device), () => now);
    Assert(migration.GetRememberedAccounts().Single().Account == allCode && !File.Exists(oldPath),
        "migration retains account and discards legacy unlock credential");
    Reject<UnauthorizedAccessException>(() => migration.Login(allCode, "wrong", true));
    now = today.AddDays(8);
    Reject<InvalidOperationException>(() => accounts.Login(allCode, "xyz"));
    now = today.AddDays(34);
    using (var again = accounts.Login(allCode, "xyz"))
    {
        Assert(again.Remaining == "剩余 1 天", "relogin preserves start");
        now = today.Date.AddDays(35);
        Reject<InvalidOperationException>(() => again.Open(id));
    }
    Reject<InvalidOperationException>(() => accounts.Login(allCode, "xyz"));
    using (var unlimited = accounts.Login(forever, "xyz"))
    {
        now = today.AddYears(20);
        Assert(unlimited.Open(id).Key.SequenceEqual(key) && unlimited.Remaining == "永久有效", "permanent access");
        Reject<UnauthorizedAccessException>(() => unlimited.Open(Guid.NewGuid()));
        Reject<UnauthorizedAccessException>(() => goodStore.Open(Guid.NewGuid(), member: unlimited));
    }
    Reject<UnauthorizedAccessException>(() => manager.Delete(adminA.Id, "memberB"));
    Reject<InvalidOperationException>(() => manager.Delete(programmer.Id, "adminA"));
    manager.Create(adminA.Id, "remove", "xyz", false);
    manager.SetEnabled(adminA.Id, "remove", false);
    manager.SetEnabled(adminA.Id, "remove", true);
    manager.Delete(adminA.Id, "remove");
    Assert(!manager.Accounts(adminA.Id).Any(x => x.Account == "REMOVE"), "member removal");
    Console.WriteLine("Offline account login, scope, library, calendar, permanence, remembered accounts, migration and deletion passed.");
    manager.SetEnabled(programmer.Id, "memberA", false);
    Reject<UnauthorizedAccessException>(() => manager.IssueMemberPhoneAccount(local, null, null, publicKey));
    Reject<UnauthorizedAccessException>(() => manager.LoginLocal("memberA", "xyz"));
    Reject<UnauthorizedAccessException>(() => manager.CheckLocalMember(local));
    Reject<UnauthorizedAccessException>(() => manager.Issue(adminA.Id, "memberA", [id], 1, publicKey, request));
    Reject<UnauthorizedAccessException>(() => manager.IssueAccount(adminA.Id, "memberA", null, 30, null, publicKey));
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
