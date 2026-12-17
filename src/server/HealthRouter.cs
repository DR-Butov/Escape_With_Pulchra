using System.Text.Json;
using Path = System.IO.Path;
using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Utils;

namespace PulchraServer;

/// <summary>Her health between raids: each body part's current and maximum hit points.</summary>
public class HealthState
{
    [JsonPropertyName("parts")]
    public Dictionary<string, PartHealth> Parts { get; set; } = new();

    /// <summary>Unix seconds of the last change, for the regeneration since.</summary>
    [JsonPropertyName("at")]
    public long At { get; set; }
}

public class PartHealth
{
    [JsonPropertyName("current")]
    public double Current { get; set; }

    [JsonPropertyName("max")]
    public double Max { get; set; }
}

/// <summary>What the client sends: a state to keep, the parts to heal fully, or a medicine to use on a part.</summary>
public class HealthRequest : IRequestData
{
    [JsonPropertyName("parts")]
    public Dictionary<string, PartHealth>? Parts { get; set; }

    [JsonPropertyName("heal")]
    public List<string>? Heal { get; set; }

    [JsonPropertyName("item")]
    public string? Item { get; set; }

    [JsonPropertyName("part")]
    public string? Part { get; set; }
}

/// <summary>
/// Keeps her health between raids in a file per profile beside this mod, regenerates it over time as the player's
/// does out of raid, heals it after the client has paid the Therapist, and uses a medicine from the player's stash on
/// it. A destroyed part (0 hit points) does not regenerate and takes a surgical kit or the Therapist.
/// </summary>
[Injectable(InjectionType.Transient, int.MaxValue, TypePriority = 400003)]
public class HealthRouter : StaticRouter
{
    private const string MedKitBaseClass = "5448f39d4bdc2d0a728b4568";

    // Hit points a minute out of raid, from the game's globals (Health.Effects.Regeneration.BodyHealth).
    private static readonly Dictionary<string, double> RegenPerMinute = new()
    {
        ["Head"] = 0.6125, ["Chest"] = 1.4, ["Stomach"] = 1.225,
        ["LeftArm"] = 1.05, ["RightArm"] = 1.05, ["LeftLeg"] = 1.1375, ["RightLeg"] = 1.1375
    };

    private static ProfileHelper _profiles = null!;
    private static SaveServer _saves = null!;
    private static ItemHelper _items = null!;
    private static ISptLogger<HealthRouter> _logger = null!;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    // Requests come in parallel (a refresh while a treatment runs): one read-change-write at a time. Shared with GearRouter.
    internal static readonly object Gate = new();

    public HealthRouter(JsonUtil jsonUtil, ProfileHelper profiles, SaveServer saves, ItemHelper items, ISptLogger<HealthRouter> logger)
        : base(jsonUtil, Routes())
    {
        _profiles = profiles;
        _saves = saves;
        _items = items;
        _logger = logger;
    }

    private static List<RouteAction> Routes() =>
    [
        new RouteAction<HealthRequest>("/pulchra/health/get", async (url, info, sessionId, output, cancellationToken) =>
        {
            await Task.CompletedTask;
            lock (Gate)
            {
                return JsonSerializer.Serialize(Current(sessionId, info.Parts));
            }
        }),
        new RouteAction<HealthRequest>("/pulchra/health/set", async (url, info, sessionId, output, cancellationToken) =>
        {
            await Task.CompletedTask;
            if (info.Parts != null && info.Parts.Count > 0)
            {
                lock (Gate)
                {
                    Write(sessionId, new HealthState { Parts = info.Parts, At = Now() });
                }
                _logger.Info($"[Escape With Pulchra] Her health kept: {Describe(info.Parts)}");
            }
            return "{}";
        }),
        new RouteAction<HealthRequest>("/pulchra/health/heal", async (url, info, sessionId, output, cancellationToken) =>
        {
            await Task.CompletedTask;
            HealthState state;
            lock (Gate)
            {
                state = Current(sessionId, null);
                foreach (string part in info.Heal ?? [])
                {
                    if (state.Parts.TryGetValue(part, out PartHealth? health))
                    {
                        health.Current = health.Max;
                    }
                }
                state.At = Now();
                Write(sessionId, state);
            }
            _logger.Info($"[Escape With Pulchra] The Therapist treated her: {string.Join(", ", info.Heal ?? [])}");
            return JsonSerializer.Serialize(state);
        }),
        new RouteAction<HealthRequest>("/pulchra/health/usemed", async (url, info, sessionId, output, cancellationToken) =>
            JsonSerializer.Serialize(await UseMedicine(sessionId, info, cancellationToken)))
    ];

    /// <summary>Her state now, with the regeneration since it was last kept. The client's maxima fill a first state.</summary>
    private static HealthState Current(MongoId sessionId, Dictionary<string, PartHealth>? maxima)
    {
        HealthState? state = Read(sessionId);
        long now = Now();
        if (state == null || state.Parts.Count == 0)
        {
            state = new HealthState { At = now };
            foreach (var (part, health) in maxima ?? [])
            {
                state.Parts[part] = new PartHealth { Current = health.Max, Max = health.Max };
            }
            Write(sessionId, state);
            return state;
        }
        double minutes = Math.Max(0, now - state.At) / 60.0;
        foreach (var (part, health) in state.Parts)
        {
            if (health.Current > 0 && health.Current < health.Max && RegenPerMinute.TryGetValue(part, out double rate))
            {
                health.Current = Math.Min(health.Max, health.Current + rate * minutes);
            }
        }
        state.At = now;
        Write(sessionId, state);
        return state;
    }

    public class MedicineResult
    {
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        [JsonPropertyName("message")] public string Message { get; set; } = "";
        [JsonPropertyName("left")] public double Left { get; set; }
        [JsonPropertyName("removed")] public bool Removed { get; set; }
        [JsonPropertyName("state")] public HealthState? State { get; set; }
    }

    /// <summary>
    /// A medkit heals her part by up to its remaining resource, one hit point per point; a surgical kit brings a
    /// destroyed part back to 1 hit point for one use. The item's resource is changed in the profile, and it goes
    /// when used up; the client mirrors that on its own copy.
    /// </summary>
    private static async Task<MedicineResult> UseMedicine(MongoId sessionId, HealthRequest request, CancellationToken cancellationToken)
    {
        MedicineResult result;
        lock (Gate)
        {
            result = UseMedicineLocked(sessionId, request);
        }
        if (result.Ok)
        {
            await _saves.SaveProfileAsync(sessionId, cancellationToken);
        }
        return result;
    }

    private static MedicineResult UseMedicineLocked(MongoId sessionId, HealthRequest request)
    {
        PmcData? pmc = _profiles.GetPmcProfile(sessionId);
        Item? item = pmc?.Inventory?.Items?.FirstOrDefault(i => i.Id.ToString() == request.Item);
        HealthState state = Current(sessionId, null);
        if (pmc == null || item == null || request.Part == null || !state.Parts.TryGetValue(request.Part, out PartHealth? part))
        {
            return new MedicineResult { Message = "no such item or part", State = state };
        }
        TemplateItem? template = _items.GetItem(item.Template).Value;
        int max = template?.Properties?.MaxHpResource ?? 0;
        double resource = item.Upd?.MedKit?.HpResource ?? max;
        bool surgery = template?.Properties?.EffectsDamage?.ContainsKey(DamageEffectType.DestroyedPart) == true;
        bool medkit = template?.Parent.ToString() == MedKitBaseClass;
        double used;
        if (part.Current <= 0)
        {
            if (!surgery)
            {
                return new MedicineResult { Message = "a destroyed part needs a surgical kit", State = state };
            }
            part.Current = 1;
            used = 1;
        }
        else if (medkit && resource > 0)
        {
            used = Math.Min(resource, Math.Ceiling(part.Max - part.Current));
            if (used <= 0)
            {
                return new MedicineResult { Message = "nothing to heal", State = state, Left = resource };
            }
            part.Current = Math.Min(part.Max, part.Current + used);
        }
        else
        {
            return new MedicineResult { Message = "not a medkit", State = state, Left = resource };
        }
        double left = resource - used;
        bool removed = left <= 0;
        if (removed)
        {
            pmc.Inventory!.Items!.RemoveAll(i => i.Id == item.Id);
        }
        else
        {
            item.Upd ??= new Upd();
            item.Upd.MedKit = new UpdMedKit { HpResource = left };
        }
        state.At = Now();
        Write(sessionId, state);
        _logger.Info($"[Escape With Pulchra] Medicine {template?.Name} on her {request.Part}: {used} used, {left} left");
        return new MedicineResult { Ok = true, Left = Math.Max(0, left), Removed = removed, State = state };
    }

    private static string Describe(Dictionary<string, PartHealth> parts) =>
        string.Join(", ", parts.Select(p => $"{p.Key} {p.Value.Current:F0}/{p.Value.Max:F0}"));

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static string PathFor(MongoId sessionId)
    {
        string folder = Path.Combine(Path.GetDirectoryName(typeof(HealthRouter).Assembly.Location)!, "data");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, $"health_{sessionId}.json");
    }

    private static HealthState? Read(MongoId sessionId)
    {
        string path = PathFor(sessionId);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<HealthState>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex)
        {
            // Never replaced by a fresh state: her wounds would be lost. The request fails instead.
            _logger.Error($"[Escape With Pulchra] Her health file {path} could not be read: {ex.Message}");
            throw;
        }
    }

    /// <summary>Through a temporary file, so a crash or a parallel read never sees half a state.</summary>
    private static void Write(MongoId sessionId, HealthState state)
    {
        string path = PathFor(sessionId);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, Json));
        File.Move(temporary, path, overwrite: true);
    }
}
