using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.DataProtection;
using MachiningMonitor.Service.Recording;

namespace MachiningMonitor.Service;
// Separate from Driver authentication. Only hashes and machine grants are persisted.

/// <summary>
/// Owns local web authentication, machine registrations and independently scoped Driver/classification
/// keys, including protected recoverable key copies.
/// </summary>
public sealed class WebAdministration(IOptions<SecurityOptions> security, IDataProtectionProvider protection)
{
    private const string Cookie = "MM.Configuration.Session";
    private readonly object gate = new();
    private readonly string path = Path.Combine(PersistentSettings.Root, "web-administration.json");
    private readonly ConcurrentDictionary<string, (string Owner, DateTimeOffset Expires)> sessions = new();
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Until)> failures = new();
    private State state = Load();

    /// <summary>
    /// Persists the web owner, authentication verifier, registered machines and retired/released machine
    /// identities.
    /// </summary>
    private sealed class State
    {
        public string Username { get; set; } = "";
        public string Salt { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public string Owner { get; set; } = "";
        public int PageIdleMinutes { get; set; } = 15;
        public List<Machine> Machines { get; set; } = [];
        public List<Guid> DeletedMachines { get; set; } = [];
        public List<Guid> ReleasedMachineIds { get; set; } = [];
    }

    /// <summary>
    /// Stores one machine owner and Driver identity with key verifiers and optional protected
    /// Driver/classification key copies.
    /// </summary>
    public sealed record Machine(Guid Id, string Owner, string DriverName, string KeySha256, string? ProtectedDriverKey = null, string? QualityKeySha256 = null, string? ProtectedQualityKey = null);

    /// <summary>
    /// Carries the local web username and password for an authentication attempt; it is not a machine
    /// device key.
    /// </summary>
    public sealed record Credentials(string Username, string Password);

    /// <summary>
    /// Carries the requested inactivity timeout for authenticated settings-page sessions.
    /// </summary>
    public sealed record PageIdleRequest(int PageIdleMinutes);

    /// <summary>
    /// Carries a machine display name and optional permanent GUID for a new registration.
    /// </summary>
    public sealed record NewMachine(string MachineName, Guid? MachineId = null);

    /// <summary>
    /// Requires explicit confirmation before replacing a machine device key and revoking its
    /// predecessor.
    /// </summary>
    public sealed record RotateKey(bool Confirm);

    /// <summary>
    /// Carries machine-removal confirmation and any required owner-password verification.
    /// </summary>
    public sealed record DeleteMachineRequest(bool Confirm, string? Password);

    /// <summary>Reads the saved administration account and machine grants, or creates an empty bootstrap state.</summary>
    private static State Load()
    {
        // A malformed existing file is an error; silently replacing it would discard access credentials and machine identity.
        var file = Path.Combine(PersistentSettings.Root, "web-administration.json");
        return File.Exists(file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(file)) ?? throw new IOException("Invalid administration configuration.") : new();
    }

    /// <summary>Persists a complete administration state through a temporary file before replacing the active in-memory state.</summary>
    private void Save(State next)
    {
        // Only publish the new state after the disk replacement succeeds, so requests do not observe an uncommitted grant.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, true);
        state = next;
    }

    /// <summary>Creates an independent administration-state snapshot so edits do not mutate the state currently used by requests.</summary>
    private State Clone() => JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(state))!;
    public bool HasCredentials
    {
        get
        {
            lock (gate)
                return state.PasswordHash.Length > 0;
        }
    }
    public int PageIdleMinutes { get { lock (gate) return state.PageIdleMinutes is >= 1 and <= 480 ? state.PageIdleMinutes : 15; } }

    /// <summary>
    /// Validates and persists the owner-authorized settings-page inactivity timeout.
    /// </summary>
    public IResult SetPageIdleMinutes(HttpContext http, int minutes)
    {
        if (!ApiSecurity.Client(http).CanConfigureRecording) return Results.StatusCode(403);
        if (minutes is < 1 or > 480) return Results.Problem(statusCode: 400, title: "Indique entre 1 e 480 minutos.");
        lock (gate) { var next = Clone(); next.PageIdleMinutes = minutes; Save(next); }
        return Results.Ok(new { pageIdleMinutes = minutes });
    }

    /// <summary>Combines configured clients with dynamically managed machine-specific Driver grants.</summary>
    public ApiClient[] Clients()
    {
        // Deleted machines are removed from effective permissions while retained historical data remains untouched.
        lock (gate)
        {
            if (state.Machines.Any(m => m.QualityKeySha256 is null))
            {
                var upgraded = Clone();
                for (var i = 0; i < upgraded.Machines.Count; i++)
                    if (upgraded.Machines[i].QualityKeySha256 is null)
                    {
                        var qualityKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                        var machine = upgraded.Machines[i];
                        upgraded.Machines[i] = machine with { QualityKeySha256 = Digest(qualityKey), ProtectedQualityKey = ProtectControlDeviceKey(machine.Id, qualityKey) };
                    }
                Save(upgraded);
            }
            var existing = security.Value.Clients.Select(c => new ApiClient { Name = c.Name, KeySha256 = c.KeySha256, CanConfigureRecording = c.CanConfigureRecording, DeviceRole = c.DeviceRole, QualitySources = c.QualitySources, MachineIds = c.MachineIds.Where(m => !state.DeletedMachines.Contains(m)).Concat(state.Machines.Where(m => m.Owner == c.Name).Select(m => m.Id)).Distinct().ToArray() });
            return existing.Concat(state.Machines.Where(m => m.QualityKeySha256 is not null).Select(m => new ApiClient { Name = "Quality-" + m.Id.ToString("N"), DeviceRole = "Quality", KeySha256 = m.QualityKeySha256!, MachineIds = [m.Id] })).Concat(state.Machines.Select(m => new ApiClient { Name = m.DriverName, KeySha256 = m.KeySha256, MachineIds = [m.Id], QualitySources = Enum.GetValues<Contracts.QualityAssessmentSource>().Where(x => x != Contracts.QualityAssessmentSource.Unknown).ToArray() })).ToArray();
        }
    }

    /// <summary>Produces the SHA-256 hexadecimal verifier used to authenticate an API key without storing its plaintext.</summary>
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Derives the administrator password verifier with the stored salt and PBKDF2 SHA-256 work factor.</summary>
    private static byte[] Password(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);

    /// <summary>Recognizes explicit browser API requests and checks their origin against this service.</summary>
    public bool IsBrowserRequest(HttpContext http)
    {
        // The custom header alone is insufficient when a different origin is supplied by a browser.
        if (http.Request.Headers["X-MM-Web"] != "1")
            return false;
        var origin = http.Request.Headers.Origin.ToString();
        return origin.Length == 0 || string.Equals(origin, $"{http.Request.Scheme}://{http.Request.Host}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Resolves a live configuration session into its effective administrator client and machine permissions.</summary>
    public ApiClient? SessionClient(HttpContext http)
    {
        if (!IsBrowserRequest(http) || !http.Request.Cookies.TryGetValue(Cookie, out var value) || value.Length > 128)
            return null;
        var hash = Digest(value);
        if (!sessions.TryGetValue(hash, out var session))
            return null;
        if (session.Expires <= DateTimeOffset.UtcNow)
        {
            sessions.TryRemove(hash, out _);
            return null;
        }

        // Sessions never authenticate Driver/ingestion endpoints.
        return Clients().FirstOrDefault(c => c.Name == session.Owner && c.CanConfigureRecording);
    }

    /// <summary>Creates a random browser session token and sets its HTTPS cookie without exposing the token in JSON.</summary>
    private void Issue(HttpContext http, string owner)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in sessions.Where(p => p.Value.Expires <= now))
            sessions.TryRemove(pair.Key, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        sessions[Digest(token)] = (owner, now.AddHours(8));
        http.Response.Cookies.Append(Cookie, token, new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/api/recording", MaxAge = TimeSpan.FromHours(8), IsEssential = true });
    }

    /// <summary>Invalidates the current browser session and expires its cookie; Driver API keys are unaffected.</summary>
    public void Logout(HttpContext http)
    {
        if (http.Request.Cookies.TryGetValue(Cookie, out var token))
            sessions.TryRemove(Digest(token), out _);
        http.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/api/recording", Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict });
    }

    /// <summary>Checks administration credentials, applies failed-attempt throttling and issues a session on success.</summary>
    public IResult Login(HttpContext http, Credentials credentials)
    {
        // Use the salted verifier for password comparison and return generic rejection details rather than disclosing which field failed.
        if (!IsBrowserRequest(http))
            return Results.StatusCode(403);
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "local";
        var now = DateTimeOffset.UtcNow;
        if (failures.TryGetValue(ip, out var failure) && failure.Count >= 5 && failure.Until > now)
            return Results.Problem(statusCode: 429, title: "Demasiadas tentativas. Tente novamente mais tarde.");
        string owner;
        lock (gate)
        {
            var salt = state.Salt.Length > 0 ? Convert.FromHexString(state.Salt) : new byte[16];
            var supplied = Password(credentials.Password is { Length: <= 1024 } ? credentials.Password : "", salt);
            var expected = state.PasswordHash.Length > 0 ? Convert.FromHexString(state.PasswordHash) : new byte[32];
            if (!CryptographicOperations.FixedTimeEquals(supplied, expected) || credentials.Username?.Trim() != state.Username || !HasCredentials)
            {
                if (failures.Count > 4096)
                    foreach (var old in failures.Where(p => p.Value.Until <= now))
                        failures.TryRemove(old.Key, out _);
                failures.AddOrUpdate(ip, (1, now.AddMinutes(15)), (_, f) => f.Until <= now ? (1, now.AddMinutes(15)) : (f.Count + 1, f.Until));
                return Results.Problem(statusCode: 401, title: "Utilizador ou palavra-passe inválidos.");
            }

            owner = state.Owner;
        }

        if (!Clients().Any(c => c.Name == owner && c.CanConfigureRecording))
            return Results.StatusCode(403);
        failures.TryRemove(ip, out _);
        Issue(http, owner);
        return Results.Ok(new { authenticated = true });
    }

    /// <summary>Creates or changes the configuration login after checking the current caller&apos;s authority.</summary>
    public IResult SetCredentials(HttpContext http, Credentials credentials)
    {
        // Persist a new salt and password verifier, then invalidate prior sessions so old access cannot continue silently.
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording)
            return Results.StatusCode(403);
        if (credentials.Username is not { Length: >= 1 and <= 128 } || string.IsNullOrWhiteSpace(credentials.Username) || credentials.Password is not { Length: >= 8 and <= 1024 })
            return Results.Problem(statusCode: 400, title: "Indique um utilizador e uma palavra-passe com pelo menos 8 caracteres.");
        lock (gate)
        {
            // A scoped administrator cannot take over an account owned by another administrator.
            if (HasCredentials && state.Owner != client.Name)
                return Results.StatusCode(403);
            var next = Clone();
            var salt = RandomNumberGenerator.GetBytes(16);
            next.Username = credentials.Username.Trim();
            next.Owner = client.Name;
            next.Salt = Convert.ToHexString(salt);
            next.PasswordHash = Convert.ToHexString(Password(credentials.Password, salt));
            Save(next);
            sessions.Clear();
            failures.Clear();
            Issue(http, client.Name);
            return Results.Ok(new { username = next.Username });
        }
    }

    /// <summary>Creates a permanent machine identity, recording configuration and dedicated Driver key for an authorized administrator.</summary>
    public IResult AddMachine(HttpContext http, NewMachine request, RecordingConfigurationStore configurations)
    {
        // Validate the proposed GUID and name before committing grants; the key hash authenticates future Driver messages.
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording)
            return Results.StatusCode(403);
        var machineName = request.MachineName?.Trim();
        if (machineName is not { Length: >= 1 and <= 128 } || machineName.Any(char.IsControl))
            return Results.Problem(statusCode: 400, title: "Indique um nome de máquina válido (até 128 caracteres).");
        lock (gate)
        {
            // Reuse the SolidSET machine-resource GUID when supplied; otherwise allocate one permanent identity.
            var id = request.MachineId ?? Guid.NewGuid();
            if (id == Guid.Empty)
                return Results.Problem(statusCode: 400, title: "O MachineId não pode ser um GUID vazio.");
            if (Clients().Any(c => c.MachineIds.Contains(id)))
                return Results.Problem(statusCode: 409, title: "Já existe uma máquina com este MachineId.");
            if (state.DeletedMachines.Contains(id) && !state.ReleasedMachineIds.Contains(id))
                return Results.Problem(statusCode: 409, title: "Confirme primeiro a reutilização deste MachineId eliminado.");
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var name = "Driver-" + Guid.NewGuid().ToString("N");
            var config = configurations.Read(id);
            config.Enabled = false;
            config.MachineName = machineName;
            configurations.Save(id, config);
            var next = Clone();
            var qualityKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            next.Machines.Add(new(id, client.Name, name, Digest(key), Protect(id, key), Digest(qualityKey), ProtectControlDeviceKey(id, qualityKey)));
            Save(next);
            return Results.Ok(new { machineId = id, machineName, driverName = name, driverKey = key });
        }
    }

    /// <summary>Imports portable settings and creates a fresh local Driver key after permission, activity and revision checks.</summary>
    public IResult ImportConfiguration(HttpContext http, RecordingConfigurationImport request, RecordingConfigurationStore configurations, RecordingJournal journal)
    {
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording)
            return Results.StatusCode(403);
        var config = RecordingConfigurationTransfer.Prepare(request.File);
        var machine = request.File.MachineId;
        lock (gate)
        {
            if (journal.All([machine]).Any(e => e.State is "starting" or "recording" or "stopping"))
                return Results.Problem(statusCode: 409, title: "Termine a gravação antes de importar configurações.");
            if (state.DeletedMachines.Contains(machine) && !state.ReleasedMachineIds.Contains(machine) && !state.Machines.Any(m => m.Id == machine))
                return Results.Problem(statusCode: 409, title: "Este MachineId pertence a uma máquina eliminada. Não foi reativada pela importação.");
            var existing = state.Machines.FirstOrDefault(m => m.Id == machine && m.Owner == client.Name);
            if (Clients().Any(c => c.MachineIds.Contains(machine)) && existing is null)
                return Results.Problem(statusCode: 403, title: "Não é possível importar configurações para este MachineId com este acesso.");
            if (existing is not null && (!request.ConfirmReplace || !request.ExpectedRevision.HasValue))
                return Results.Problem(statusCode: 409, title: "Confirme a substituição da configuração existente.");
            if (existing is null && (request.ConfirmReplace || request.ExpectedRevision.HasValue))
                return Results.Problem(statusCode: 409, title: "A lista de máquinas mudou. Reveja a importação.");
            if (existing is not null) config.MachineName = configurations.Read(machine).MachineName;
            // Destination authentication is newly generated; no source verifier or ciphertext is trusted.
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var next = Clone();
            var qualityKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var entry = new Machine(machine, client.Name, existing?.DriverName ?? "Driver-" + Guid.NewGuid().ToString("N"), Digest(key), Protect(machine, key), existing?.QualityKeySha256 ?? Digest(qualityKey), existing?.ProtectedQualityKey ?? ProtectControlDeviceKey(machine, qualityKey));
            if (existing is null)
                next.Machines.Add(entry);
            else
                next.Machines[next.Machines.FindIndex(m => m.Id == machine)] = entry;
            var saved = configurations.Import(machine, config, request.ExpectedRevision, () => Save(next));
            return Results.Ok(new { machineId = machine, machineName = saved.MachineName, driverKey = key, created = existing is null });
        }
    }

    /// <summary>
    /// Coordinates an authorized machine GUID change across registration, recording configuration and
    /// journal history with rollback on failure.
    /// </summary>
    public IResult ChangeIdentity(HttpContext http, Guid machine, NewIdentity request, RecordingConfigurationStore configurations, RecordingJournal journal)
    {
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine)) return Results.StatusCode(403);
        lock (gate)
        {
            var entry = state.Machines.FirstOrDefault(m => m.Id == machine && m.Owner == client.Name);
            if (entry is null) return Results.Problem(statusCode: 409, title: "Esta máquina tem identidade definida no ficheiro do serviço.");
            var id = request.MachineId;
            if (id == machine) return Results.Ok(new { machineId = id, configuration = request.Configuration is null ? configurations.Read(machine) : configurations.Save(machine, request.Configuration) });
            if (id == Guid.Empty) return Results.Problem(statusCode: 400, title: "Indique um MachineId válido.");
            if (Clients().Any(c => c.MachineIds.Contains(id)) || (state.DeletedMachines.Contains(id) && !state.ReleasedMachineIds.Contains(id))) return Results.Problem(statusCode: 409, title: "Este MachineId já está em utilização ou pertence a uma máquina eliminada.");
            if (journal.All([machine]).Any(e => e.State is "starting" or "recording" or "stopping")) return Results.Problem(statusCode: 409, title: "Termine a gravação antes de alterar o MachineId.");
            var key = entry.ProtectedDriverKey is null ? null : protection.CreateProtector("MachiningMonitor.DriverKeys.v1", machine.ToString("D")).Unprotect(entry.ProtectedDriverKey);
            var next = Clone();
            next.Machines[next.Machines.FindIndex(m => m.Id == machine)] = entry with { Id = id, ProtectedDriverKey = key is null ? null : Protect(id, key), ProtectedQualityKey = entry.ProtectedQualityKey is null ? null : ProtectControlDeviceKey(id, protection.CreateProtector("MachiningMonitor.QualityKeys.v1", machine.ToString("D")).Unprotect(entry.ProtectedQualityKey)) };
            var previous = Clone();
            configurations.ChangeIdentity(machine, id, () =>
            {
                try { journal.ChangeIdentity(machine, id, () => Save(next)); }
                catch { Save(previous); throw; }
            }, request.Configuration);
            return Results.Ok(new { machineId = id, configuration = configurations.Read(id) });
        }
    }

    /// <summary>
    /// Reports whether a machine GUID is active, retired or available without changing its ownership.
    /// </summary>
    public IResult IdentityAvailability(HttpContext http, Guid machine)
    {
        if (!ApiSecurity.Client(http).CanConfigureRecording) return Results.StatusCode(403);
        lock (gate) return Results.Ok(new { deleted = state.DeletedMachines.Contains(machine) && !state.ReleasedMachineIds.Contains(machine) && !state.Machines.Any(m => m.Id == machine) });
    }

    /// <summary>
    /// Requires explicit owner confirmation before making a deleted machine GUID reusable.
    /// </summary>
    public sealed record ReleaseIdentityRequest(bool Confirm);

    /// <summary>
    /// Archives a deleted machine&apos;s configuration/history under another GUID before allowing reuse,
    /// refusing active recordings or registrations.
    /// </summary>
    public IResult ReleaseDeletedIdentity(HttpContext http, Guid machine, ReleaseIdentityRequest request, RecordingConfigurationStore configurations, RecordingJournal journal)
    {
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording || state.Owner != client.Name) return Results.StatusCode(403);
        lock (gate)
        {
            if (!request.Confirm) return Results.Problem(statusCode: 400, title: "Confirme a reutilização do MachineId eliminado.");
            if (state.Machines.Any(m => m.Id == machine) || Clients().Any(c => c.MachineIds.Contains(machine))) return Results.Problem(statusCode: 409, title: "Este MachineId está em utilização.");
            if (!state.DeletedMachines.Contains(machine)) return Results.Problem(statusCode: 409, title: "Este MachineId não pertence a uma máquina eliminada.");
            if (state.ReleasedMachineIds.Contains(machine)) return Results.Ok(new { released = machine });
            if (journal.All([machine]).Any(e => e.State is "starting" or "recording" or "stopping")) return Results.Problem(statusCode: 409, title: "Ainda existe uma gravação ativa com este MachineId.");
            var archive = Guid.NewGuid();
            var previous = Clone();
            var next = Clone();
            next.DeletedMachines.Add(archive);
            next.ReleasedMachineIds.Add(machine);
            configurations.ChangeIdentity(machine, archive, () =>
            {
                try { journal.ChangeIdentity(machine, archive, () => Save(next)); }
                catch { Save(previous); throw; }
            });
            return Results.Ok(new { released = machine, archivedMachineId = archive });
        }
    }

    /// <summary>
    /// Carries the replacement permanent machine GUID and optional recording configuration used during
    /// identity transfer.
    /// </summary>
    public sealed record NewIdentity(Guid MachineId, MachineRecordingConfiguration? Configuration = null);

    /// <summary>Encrypts the recoverable Driver key with a purpose bound to this permanent machine GUID.</summary>
    private string Protect(Guid machine, string key) => protection.CreateProtector("MachiningMonitor.DriverKeys.v1", machine.ToString("D")).Protect(key);
    // Serialize start reservation with removal so queued events cannot restart a removed machine.

    /// <summary>Runs the recording-start reservation while serializing it against machine deletion.</summary>
    public bool ReserveStart(Guid machine, Action reserve, Func<bool>? configurationStillCurrent = null)
    {
        // The callback persists the launch decision before another request can remove the machine grant.
        lock (gate)
        {
            if (!Clients().Any(c => c.MachineIds.Contains(machine)) || configurationStillCurrent?.Invoke() == false)
                return false;
            reserve();
            return true;
        }
    }

    /// <summary>Returns the account information needed to request explicit confirmation before deleting a machine.</summary>
    public IResult DeletionAccount(HttpContext http)
    {
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording)
            return Results.StatusCode(403);
        lock (gate)
            return Results.Ok(new { canConfirm = HasCredentials && state.Owner == client.Name, username = HasCredentials && state.Owner == client.Name ? state.Username : "" });
    }

    /// <summary>Checks the administrator password required for a destructive machine-removal request.</summary>
    private IResult? ConfirmDeletionPassword(HttpContext http, ApiClient client, string? password)
    {
        // Called under gate, so password/account changes cannot race with this deletion.
        if (!HasCredentials)
            return Results.Problem(statusCode: 409, title: "Defina primeiro um utilizador e uma palavra-passe para acesso à configuração.");
        if (state.Owner != client.Name)
            return Results.Problem(statusCode: 403, title: "A conta da página não está associada a este administrador.");
        if (string.IsNullOrEmpty(password) || password.Length > 1024)
            return Results.Problem(statusCode: 400, title: "Introduza a palavra-passe do utilizador da página.");
        var id = "delete:" + client.Name + "|" + http.Connection.RemoteIpAddress;
        var now = DateTimeOffset.UtcNow;
        if (failures.TryGetValue(id, out var failure) && failure.Count >= 5 && failure.Until > now)
            return Results.Problem(statusCode: 429, title: "Demasiadas tentativas. Tente novamente mais tarde.");
        var supplied = Password(password, Convert.FromHexString(state.Salt));
        if (!CryptographicOperations.FixedTimeEquals(supplied, Convert.FromHexString(state.PasswordHash)))
        {
            failures.AddOrUpdate(id, (1, now.AddMinutes(15)), (_, f) => f.Until <= now ? (1, now.AddMinutes(15)) : (f.Count + 1, f.Until));
            return Results.Problem(statusCode: 403, title: "Palavra-passe incorreta. A máquina não foi eliminada.");
        }

        failures.TryRemove(id, out _);
        return null;
    }

    /// <summary>Removes an authorized machine grant only after confirmation and checks for active recordings.</summary>
    public IResult DeleteMachine(HttpContext http, Guid machine, DeleteMachineRequest request, RecordingJournal journal, RecordingConfigurationStore configurations)
    {
        // Disable future recording and retain a deleted-machine marker; recording files and historical journal entries are not deleted.
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine))
            return Results.StatusCode(403);
        if (!request.Confirm)
            return Results.Problem(statusCode: 400, title: "Confirme a eliminação da máquina.");
        lock (gate)
        {
            if (state.Machines.Any(m => m.Id == machine && m.Owner != client.Name))
                return Results.StatusCode(403);
            var passwordError = ConfirmDeletionPassword(http, client, request.Password);
            if (passwordError is not null)
                return passwordError;
            if (journal.All().Any(e => e.MachineId == machine && e.State is "starting" or "recording" or "stopping"))
                return Results.Problem(statusCode: 409, title: "Não é possível eliminar uma máquina com uma gravação em curso.");
            var config = configurations.Read(machine);
            config.Enabled = false;
            configurations.Save(machine, config);
            var next = Clone();
            next.Machines.RemoveAll(m => m.Id == machine);
            next.ReleasedMachineIds.Remove(machine);
            if (!next.DeletedMachines.Contains(machine))
                next.DeletedMachines.Add(machine);
            Save(next);
            return Results.Ok(new { removed = machine });
        }
    }

    /// <summary>Returns the protected Driver key only to a permitted administrator and reports when the saved ciphertext cannot be read.</summary>
    public IResult DriverKey(HttpContext http, Guid machine)
    {
        // Decryption is tied to the machine purpose and Windows-protected key ring; the recovered key must still match its verifier.
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine))
            return Results.StatusCode(403);
        lock (gate)
        {
            var entry = state.Machines.FirstOrDefault(m => m.Id == machine && m.Owner == client.Name);
            if (entry is null)
                return Results.Ok(new { available = false, canRotate = false, reason = "external" });
            if (string.IsNullOrEmpty(entry.ProtectedDriverKey))
                return Results.Ok(new { available = false, canRotate = true, reason = "legacy" });
            try
            {
                var key = protection.CreateProtector("MachiningMonitor.DriverKeys.v1", machine.ToString("D")).Unprotect(entry.ProtectedDriverKey);
                if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Digest(key)), Convert.FromHexString(entry.KeySha256)))
                    throw new CryptographicException();
                return Results.Ok(new { available = true, canRotate = true, machineId = machine, driverKey = key });
            }
            catch (CryptographicException)
            {
                return Results.Ok(new { available = false, canRotate = true, reason = "unreadable" });
            }
        }
    }

    /// <summary>Rotates a machine&apos;s Driver key after explicit confirmation and persists its new verifier and protected copy.</summary>
    public IResult ReplaceDriverKey(HttpContext http, Guid machine, RotateKey request)
    {
        // Replacing the verifier immediately invalidates the previous key; callers must distribute the replacement to the Driver.
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine))
            return Results.StatusCode(403);
        if (!request.Confirm)
            return Results.Problem(statusCode: 400, title: "Confirme a substituição da chave do Driver.");
        lock (gate)
        {
            var index = state.Machines.FindIndex(m => m.Id == machine && m.Owner == client.Name);
            if (index < 0)
                return Results.StatusCode(403);
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var next = Clone();
            next.Machines[index] = next.Machines[index] with
            {
                KeySha256 = Digest(key),
                ProtectedDriverKey = Protect(machine, key)
            };
            Save(next);
            return Results.Ok(new { machineId = machine, driverKey = key });
        }
    }

    /// <summary>Returns the recoverable control-device key to its machine administrator.</summary>
    public IResult ControlDeviceKey(HttpContext http, Guid machine)
    {
        // Decryption is tied to the machine purpose and Windows-protected key ring; the recovered key must still match its verifier.
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine))
            return Results.StatusCode(403);
        lock (gate)
        {
            var entry = state.Machines.FirstOrDefault(m => m.Id == machine && m.Owner == client.Name);
            if (entry is null)
                return Results.Ok(new { available = false, canRotate = false, reason = "external" });
            if (string.IsNullOrEmpty(entry.ProtectedQualityKey))
                return Results.Ok(new { available = false, canRotate = true, reason = "legacy" });
            try
            {
                var key = protection.CreateProtector("MachiningMonitor.QualityKeys.v1", machine.ToString("D")).Unprotect(entry.ProtectedQualityKey);
                if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Digest(key)), Convert.FromHexString(entry.QualityKeySha256 ?? "")))
                    throw new CryptographicException();
                return Results.Ok(new { available = true, canRotate = true, machineId = machine, qualityKey = key });
            }
            catch (CryptographicException)
            {
                return Results.Ok(new { available = false, canRotate = true, reason = "unreadable" });
            }
        }
    }

    /// <summary>Rotates a machine&apos;s control-device key after explicit confirmation and persists its new verifier and protected copy.</summary>
    public IResult ReplaceControlDeviceKey(HttpContext http, Guid machine, RotateKey request)
    {
        // Replacing the verifier immediately invalidates the previous key; callers must distribute the replacement to the control device.
        var client = ApiSecurity.Client(http);
        if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine))
            return Results.StatusCode(403);
        if (!request.Confirm)
            return Results.Problem(statusCode: 400, title: "Confirme a substituição da chave do dispositivo de controlo.");
        lock (gate)
        {
            var index = state.Machines.FindIndex(m => m.Id == machine && m.Owner == client.Name);
            if (index < 0)
                return Results.StatusCode(403);
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var next = Clone();
            next.Machines[index] = next.Machines[index] with
            {
                QualityKeySha256 = Digest(key),
                ProtectedQualityKey = ProtectControlDeviceKey(machine, key)
            };
            Save(next);
            return Results.Ok(new { machineId = machine, qualityKey = key });
        }
    }


    /// <summary>Protects control-device credentials independently of Driver keys and machine identities.</summary>
    // Persisted Quality-key field names, protector purpose and HTTP routes remain stable for deployed clients.
    private string ProtectControlDeviceKey(Guid machine, string key) => protection.CreateProtector("MachiningMonitor.QualityKeys.v1", machine.ToString("D")).Protect(key);

    /// <summary>Registers browser authentication, administrator account and machine-management HTTP endpoints.</summary>
    public static void Map(WebApplication app)
    {
        // Keep configuration access separate from ingestion credentials and apply machine permission checks inside each operation.
        app.MapGet("/api/recording/machine-id/{machine}", (Guid machine, HttpContext http, WebAdministration access) => access.IdentityAvailability(http, machine));
        app.MapPost("/api/recording/deleted-machine/{machine}/release", (Guid machine, ReleaseIdentityRequest request, HttpContext http, WebAdministration access, RecordingConfigurationStore store, RecordingJournal journal) =>
        {
            try { return access.ReleaseDeletedIdentity(http, machine, request, store, journal); }
            catch (ArgumentException error) { return Results.Problem(statusCode: 400, title: error.Message); }
        });
        app.MapPut("/api/recording/machines/{machine}/identity", (Guid machine, NewIdentity request, HttpContext http, WebAdministration access, RecordingConfigurationStore store, RecordingJournal journal) =>
        {
            try { return access.ChangeIdentity(http, machine, request, store, journal); }
            catch (ConfigurationConflictException) { return Results.Problem(statusCode: 409, title: "A configuração mudou. Recarregue antes de guardar."); }
            catch (ArgumentException error) { return Results.Problem(statusCode: 400, title: error.Message); }
        });
        app.MapGet("/api/recording/machine-id", (HttpContext http) => ApiSecurity.Client(http).CanConfigureRecording ? Results.Ok(new { machineId = Guid.NewGuid() }) : Results.StatusCode(403));
        app.MapGet("/api/recording/access/status", (WebAdministration access) => Results.Ok(new { passwordEnabled = access.HasCredentials }));
        app.MapGet("/api/recording/access/current", (HttpContext http, WebAdministration access) => access.DeletionAccount(http));
        app.MapGet("/api/recording/access/idle", (HttpContext http, WebAdministration access) => ApiSecurity.Client(http).CanConfigureRecording ? Results.Ok(new { pageIdleMinutes = access.PageIdleMinutes }) : Results.StatusCode(403));
        app.MapPut("/api/recording/access/idle", (HttpContext http, PageIdleRequest request, WebAdministration access) => access.SetPageIdleMinutes(http, request.PageIdleMinutes));
        app.MapPost("/api/recording/access/login", (HttpContext http, Credentials credentials, WebAdministration access) => access.Login(http, credentials));
        app.MapPost("/api/recording/access/logout", (HttpContext http, WebAdministration access) =>
        {
            access.Logout(http);
            return Results.Ok();
        });
        app.MapPut("/api/recording/access/credentials", (HttpContext http, Credentials credentials, WebAdministration access) => access.SetCredentials(http, credentials));
        app.MapPost("/api/recording/machines", (HttpContext http, NewMachine request, WebAdministration access, RecordingConfigurationStore configurations) => access.AddMachine(http, request, configurations));
        app.MapGet("/api/recording/quality-key/{machine}", (HttpContext http, Guid machine, WebAdministration access) => access.ControlDeviceKey(http, machine));
        app.MapPost("/api/recording/quality-key/{machine}", (HttpContext http, Guid machine, RotateKey request, WebAdministration access) => access.ReplaceControlDeviceKey(http, machine, request));
        app.MapGet("/api/recording/driver-key/{machine}", (HttpContext http, Guid machine, WebAdministration access) => access.DriverKey(http, machine));
        app.MapPost("/api/recording/driver-key/{machine}", (HttpContext http, Guid machine, RotateKey request, WebAdministration access) => access.ReplaceDriverKey(http, machine, request));
        app.MapPost("/api/recording/remove-machine/{machine}", (HttpContext http, Guid machine, DeleteMachineRequest request, WebAdministration access, RecordingJournal journal, RecordingConfigurationStore configurations) => access.DeleteMachine(http, machine, request, journal, configurations));
    }
}
