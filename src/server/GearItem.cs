using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Utils;

namespace PulchraServer;

/// <summary>
/// An item built from the game's equipment template, holding her gear as real items in the player's profile.
/// See docs/Gear Window.md.
/// </summary>
[Injectable(InjectionType.Transient, int.MaxValue, TypePriority = 100001)]
public class GearItem(CustomItemService customItems, TemplateTable templates, ISptLogger<GearItem> logger) : IOnLoad
{
    public const string GearTemplateId = "70756c6368726100006b6965"; // the client plugin looks for this id
    public const string DogtagTemplateId = "70756c6368726100006b6967";
    private const string BearDogtagId = "59f32bb586f774757e1e8442";
    private const string DogtagSlot = "Dogtag";
    private const string EquipmentTemplateId = "55d7217a4bdc2d86028b456d";
    private const string InventoryParentId = "55d720f24bdc2d88028b456d";
    private const string ContainersHandbookId = "5b5f6fa186f77409407a7eb7";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var result = customItems.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = new MongoId(EquipmentTemplateId),
            ParentId = new MongoId(InventoryParentId),
            NewId = new MongoId(GearTemplateId),
            NewItemName = "pulchra_gear",
            HandbookParentId = ContainersHandbookId,
            HandbookPriceRoubles = 1,
            FleaPriceRoubles = 1,
            AddToHandbook = false,
            AddToFleaPriceDb = false,
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["ru"] = new() { Name = "Снаряжение напарницы", ShortName = "Напарница", Description = "Что надето на Пульхру." },
                ["en"] = new() { Name = "Companion's gear", ShortName = "Companion", Description = "What Pulchra wears." }
            }
        });
        if (result.Success != true)
        {
            logger.Error($"[Escape With Pulchra] Could not create the gear item: {string.Join("; ", result.Errors ?? [])}");
            return Task.CompletedTask;
        }
        CreateDogtag();
        return Task.CompletedTask;
    }

    /// <summary>Her own dogtag item, for its description. Only her gear item's slot accepts it.</summary>
    private void CreateDogtag()
    {
        TemplateItem original = templates.Items[new MongoId(BearDogtagId)];
        var result = customItems.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = new MongoId(BearDogtagId),
            ParentId = original.Parent,
            NewId = new MongoId(DogtagTemplateId),
            NewItemName = "pulchra_dogtag",
            HandbookParentId = ContainersHandbookId,
            HandbookPriceRoubles = 1,
            FleaPriceRoubles = 1,
            AddToHandbook = false,
            AddToFleaPriceDb = false,
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["ru"] = new()
                {
                    Name = "Жетон Пульхры",
                    ShortName = "Пульхра",
                    Description = "Личный жетон Пульхры Феллини. Владелица настаивает, что потерять его не планирует, и советует вам тоже об этом не думать."
                },
                ["en"] = new()
                {
                    Name = "Pulchra's dogtag",
                    ShortName = "Pulchra",
                    Description = "Pulchra Fellini's personal dogtag. Its owner insists she does not plan on losing it, and advises you not to think about it either."
                }
            }
        });
        if (result.Success != true)
        {
            logger.Error($"[Escape With Pulchra] Could not create her dogtag: {string.Join("; ", result.Errors ?? [])}");
            return;
        }
        Slot slot = templates.Items[new MongoId(GearTemplateId)].Properties!.Slots!.First(s => s.Name == DogtagSlot);
        slot.Properties!.Filters!.First().Filter!.Add(new MongoId(DogtagTemplateId));
    }
}

/// <summary>A generated bot's items, sent by the client.</summary>
public class GearFillRequest : IRequestData
{
    [JsonPropertyName("equipment")]
    public string? Equipment { get; set; }

    [JsonPropertyName("items")]
    public List<Item>? Items { get; set; }

    [JsonPropertyName("random")]
    public bool? Random { get; set; }

    /// <summary>On a save: each item she wore in the raid (a copy with a new id) to the item of her gear it came from.</summary>
    [JsonPropertyName("originals")]
    public Dictionary<string, string>? Originals { get; set; }

    /// <summary>On a loss: the map she died on, for the insurer's letter.</summary>
    [JsonPropertyName("location")]
    public string? Location { get; set; }

    /// <summary>Slots whose item never went into the raid: left alone.</summary>
    [JsonPropertyName("kept")]
    public List<string>? Kept { get; set; }

    /// <summary>On a loss: her items the player carried out himself, which the insurer does not return.</summary>
    [JsonPropertyName("taken")]
    public List<string>? Taken { get; set; }

    /// <summary>On a report of what the player took off her: what of it he lost with his own death.</summary>
    [JsonPropertyName("lostWith")]
    public List<string>? LostWith { get; set; }

    /// <summary>The same when a request is sent again because its answer was lost.</summary>
    [JsonPropertyName("request")]
    public string? Request { get; set; }
}

/// <summary>Puts the gear item in the player's hidden quest stash, or takes it out again to undo the test.</summary>
[Injectable(InjectionType.Transient, int.MaxValue, TypePriority = 400002)]
public class GearRouter : StaticRouter
{
    // A far corner of the 8x40 quest stash, away from the few quest items kept there.
    private const int CellX = 7;
    private const int CellY = 39;
    private const int MongoIdLength = 24;
    private const string PocketsTemplateId = "627a4e6b255f7527fb05a0f6";
    private const string PocketsSlot = "Pockets";
    private const string DogtagSlot = "Dogtag";
    private const string HerName = "Пульхра";
    private const string FilledTag = "pulchra_filled"; // marks that her one random set was given
    private static readonly string[] SlotsNotCopied = ["SecuredContainer", DogtagSlot, PocketsSlot];

    private static ProfileHelper _profiles = null!;
    private static SaveServer _saves = null!;
    private static ISptLogger<GearRouter> _logger = null!;
    private static InsuranceService _insurance = null!;
    private static TemplateTable _templates = null!;
    private static readonly Dictionary<string, string> LastRequest = new(); // by session
    private const string Done = "{\"ok\":true}";
    private const string NotDone = "{\"ok\":false}";

    /// <summary>What a change did. <see cref="RefusedButChanged"/>: not done, yet the profile changed and is saved.</summary>
    private enum Outcome { Done, Refused, RefusedButChanged }

    public GearRouter(JsonUtil jsonUtil, ProfileHelper profiles, SaveServer saves, InsuranceService insurance, TemplateTable templates, ISptLogger<GearRouter> logger)
        : base(jsonUtil, Routes())
    {
        _profiles = profiles;
        _saves = saves;
        _insurance = insurance;
        _templates = templates;
        _logger = logger;
    }

    private static List<RouteAction> Routes() =>
    [
        new RouteAction<EmptyRequestData>("/pulchra/gear/ensure", async (url, info, sessionId, output, cancellationToken) =>
        {
            await Ensure(sessionId, cancellationToken);
            return "{}";
        }),
        new RouteAction<GearFillRequest>("/pulchra/gear/fill", async (url, info, sessionId, output, cancellationToken) =>
        {
            return await Answer("Fill", () => Fill(sessionId, info), sessionId, info, cancellationToken);
        }),
        new RouteAction<GearFillRequest>("/pulchra/gear/save", async (url, info, sessionId, output, cancellationToken) =>
        {
            return await Answer("Save", () => Save(sessionId, info) ? Outcome.Done : Outcome.Refused, sessionId, info, cancellationToken);
        }),
        new RouteAction<GearFillRequest>("/pulchra/gear/lost", async (url, info, sessionId, output, cancellationToken) =>
        {
            return await Answer("Lost", () => Lost(sessionId, info) ? Outcome.Done : Outcome.Refused, sessionId, info, cancellationToken);
        }),
        new RouteAction<GearFillRequest>("/pulchra/gear/taken", async (url, info, sessionId, output, cancellationToken) =>
        {
            return await Answer("Taken", () => Taken(sessionId, info) ? Outcome.Done : Outcome.Refused, sessionId, info, cancellationToken);
        }),
        new RouteAction<EmptyRequestData>("/pulchra/gear/remove", async (url, info, sessionId, output, cancellationToken) =>
        {
            await Remove(sessionId, cancellationToken);
            return "{}";
        })
    ];

    /// <summary>
    /// Changes the profile under the mod's lock, saves it, and says whether it was done. A request that comes again
    /// with the same id is not done twice. A change refused after it changed the profile still saves it.
    /// </summary>
    private static async Task<string> Answer(string what, Func<Outcome> change, MongoId sessionId, GearFillRequest request, CancellationToken cancellationToken)
    {
        try
        {
            Outcome outcome = Outcome.Done;
            lock (HealthRouter.Gate)
            {
                string session = sessionId.ToString();
                bool again = request.Request != null && LastRequest.TryGetValue(session, out string? last) && last == request.Request;
                if (!again)
                {
                    outcome = change();
                    if (outcome == Outcome.Refused)
                    {
                        return NotDone;
                    }
                    if (outcome == Outcome.Done && request.Request != null)
                    {
                        LastRequest[session] = request.Request;
                    }
                }
            }
            await _saves.SaveProfileAsync(sessionId, cancellationToken);
            return outcome == Outcome.Done ? Done : NotDone;
        }
        catch (Exception ex)
        {
            _logger.Error($"[Escape With Pulchra] {what} failed: {ex}");
            return NotDone;
        }
    }

    private static async Task Ensure(MongoId sessionId, CancellationToken cancellationToken)
    {
        PmcData? pmc = _profiles.GetPmcProfile(sessionId);
        List<Item>? items = pmc?.Inventory?.Items;
        if (pmc?.Inventory?.QuestStashItems == null || items == null)
        {
            _logger.Error("[Escape With Pulchra] Gear item: the profile has no quest stash");
            return;
        }
        var template = new MongoId(GearItem.GearTemplateId);
        Item? gear = items.FirstOrDefault(i => i.Template == template);
        bool changed = false;
        if (gear == null)
        {
            gear = new Item
            {
                Id = NewId(),
                Template = template,
                ParentId = pmc.Inventory.QuestStashItems.ToString(),
                SlotId = "hideout",
                Location = new ItemLocation { X = CellX, Y = CellY, R = ItemRotation.Horizontal, IsSearched = true }
            };
            items.Add(gear);
            changed = true;
        }
        // Pockets are built into a character, so no item in the game could fill this slot.
        string gearId = gear.Id.ToString();
        if (!items.Any(i => i.ParentId == gearId && i.SlotId == PocketsSlot))
        {
            items.Add(new Item { Id = NewId(), Template = new MongoId(PocketsTemplateId), ParentId = gearId, SlotId = PocketsSlot });
            changed = true;
        }
        // A complete record, like a real dogtag's, and her own item. Replaces the earlier plain dogtag.
        var dogtagTemplate = new MongoId(GearItem.DogtagTemplateId);
        Item? dogtag = items.FirstOrDefault(i => i.ParentId == gearId && i.SlotId == DogtagSlot);
        if (dogtag == null || dogtag.Template != dogtagTemplate)
        {
            if (dogtag != null)
            {
                items.Remove(dogtag);
            }
            items.Add(new Item
            {
                Id = NewId(),
                Template = dogtagTemplate,
                ParentId = gearId,
                SlotId = DogtagSlot,
                Upd = new Upd
                {
                    Dogtag = new UpdDogtag
                    {
                        AccountId = "",
                        ProfileId = pmc.Id.ToString(),
                        Nickname = HerName,
                        Side = default, // as on the player's own dogtag
                        Level = pmc.Info?.Level ?? 1,
                        Time = "0001-01-01T00:00:00",
                        Status = "",
                        KillerAccountId = "",
                        KillerProfileId = "",
                        KillerName = "",
                        WeaponName = "",
                        CarriedByGroupMember = false
                    }
                }
            });
            changed = true;
        }
        if (!changed)
        {
            return;
        }
        await _saves.SaveProfileAsync(sessionId, cancellationToken);
        _logger.Info("[Escape With Pulchra] Gear item ready in the quest stash");
    }

    /// <summary>
    /// Copies a generated bot's gear onto her, once, and only when she has none: two items in one slot would be lost.
    /// When she wears gear already, the set counts as given and that mark is saved, so the client stops asking.
    /// </summary>
    private static Outcome Fill(MongoId sessionId, GearFillRequest request)
    {
        List<Item>? items = _profiles.GetPmcProfile(sessionId)?.Inventory?.Items;
        Item? gear = FindGear(items);
        if (items == null || gear == null || !Valid(request))
        {
            return Outcome.Refused;
        }
        if (gear.Upd?.Tag?.Name == FilledTag)
        {
            // Asked again while the client still sees no mark: a save of it may have failed, so it is saved again.
            return Outcome.RefusedButChanged;
        }
        string gearId = gear.Id.ToString();
        string? pocketsId = items.FirstOrDefault(i => i.ParentId == gearId && i.SlotId == PocketsSlot)?.Id.ToString();
        bool dressed = items.Any(i => (i.ParentId == gearId && i.SlotId != PocketsSlot && i.SlotId != DogtagSlot)
            || (pocketsId != null && i.ParentId == pocketsId));
        if (dressed)
        {
            // Counts as given: otherwise a set would come for free whenever she is bare at a game start.
            gear.Upd ??= new Upd();
            gear.Upd.Tag = new UpdTag { Name = FilledTag, Color = 0 };
            _logger.Info("[Escape With Pulchra] Random gear: not given, she has gear already; marked as given");
            return Outcome.RefusedButChanged;
        }
        List<Item> added = Copy(items, gear, request, [], out _);
        items.AddRange(added);
        gear.Upd ??= new Upd();
        gear.Upd.Tag = new UpdTag { Name = FilledTag, Color = 0 };
        _logger.Info($"[Escape With Pulchra] Random gear: {added.Count} items");
        return Outcome.Done;
    }

    /// <summary>She came back alive: what she carries replaces what she took. The new items are made before the old go.</summary>
    private static bool Save(MongoId sessionId, GearFillRequest request)
    {
        PmcData? pmc = _profiles.GetPmcProfile(sessionId);
        List<Item>? items = pmc?.Inventory?.Items;
        Item? gear = FindGear(items);
        if (items == null || gear == null || !Valid(request))
        {
            _logger.Error("[Escape With Pulchra] Save: no gear item, or no items of hers sent; nothing changed");
            return false;
        }
        var kept = new HashSet<string>(request.Kept ?? []);
        List<Item> added = Copy(items, gear, request, kept, out Dictionary<string, string> newIds);
        HashSet<string> old = Clear(items, gear, kept);
        items.AddRange(added);
        int insured = CarryInsurance(pmc, old, newIds, request.Originals);
        _logger.Info($"[Escape With Pulchra] She came back: gear saved, {added.Count} items, insurance kept on {insured}, slots left alone: {kept.Count}");
        return true;
    }

    /// <summary>She died: all but her pockets and dogtag are gone. Optionally she gets a new random set on the next game start.</summary>
    private static bool Lost(MongoId sessionId, GearFillRequest request)
    {
        PmcData? pmc = _profiles.GetPmcProfile(sessionId);
        List<Item>? items = pmc?.Inventory?.Items;
        Item? gear = FindGear(items);
        if (pmc == null || items == null || gear == null)
        {
            return false;
        }
        var kept = new HashSet<string>(request.Kept ?? []);
        HashSet<string> doomed = Doomed(items, gear, kept);
        int insured = SendInsured(sessionId, pmc, items, doomed.Except(request.Taken ?? []).ToHashSet(), request.Location);
        items.RemoveAll(i => doomed.Contains(i.Id.ToString()));
        // Insurance on whatever else of hers is gone, such as items the insurer does not take back.
        pmc.InsuredItems?.RemoveAll(i => i.ItemId != null && doomed.Contains(i.ItemId.Value.ToString()));
        if (request.Random == true && gear.Upd != null)
        {
            gear.Upd.Tag = null;
        }
        _logger.Info($"[Escape With Pulchra] She died: removed {doomed.Count} items, {request.Taken?.Count ?? 0} of them with the player, {insured} insured ones go to the insurer, new random set {request.Random == true}");
        return true;
    }

    /// <summary>
    /// Her gear was not saved and stays as it was, but the player took some of it off her in the raid: those items leave
    /// her gear, with what is in them, and their insurance, or he would have them twice. What he lost with his own death
    /// goes to the insurer first where insured, as at her death. Only items under her gear go, never her pockets or her
    /// dogtag.
    /// </summary>
    private static bool Taken(MongoId sessionId, GearFillRequest request)
    {
        PmcData? pmc = _profiles.GetPmcProfile(sessionId);
        List<Item>? items = pmc?.Inventory?.Items;
        Item? gear = FindGear(items);
        if (pmc == null || items == null || gear == null || (request.Taken == null && request.LostWith == null))
        {
            return false;
        }
        HashSet<string> hers = Doomed(items, gear, []);
        HashSet<string> kept = WithContents(items, (request.Taken ?? []).Where(hers.Contains));
        // What is inside an item he kept stays his, even if listed as lost.
        HashSet<string> lost = WithContents(items, (request.LostWith ?? []).Where(hers.Contains));
        lost.ExceptWith(kept);
        int insured = SendInsured(sessionId, pmc, items, lost, request.Location);
        var doomed = new HashSet<string>(kept);
        doomed.UnionWith(lost);
        items.RemoveAll(i => doomed.Contains(i.Id.ToString()));
        pmc.InsuredItems?.RemoveAll(i => i.ItemId != null && doomed.Contains(i.ItemId.Value.ToString()));
        _logger.Info($"[Escape With Pulchra] Her gear stays, less what the player took off her: {kept.Count} items kept by him, "
            + $"{lost.Count} lost with him ({insured} insured ones go to the insurer)");
        return true;
    }

    /// <summary>The given items and everything in them.</summary>
    private static HashSet<string> WithContents(List<Item> items, IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids);
        for (int before = -1; before != set.Count;)
        {
            before = set.Count;
            set.UnionWith(items.Where(i => i.ParentId != null && set.Contains(i.ParentId)).Select(i => i.Id.ToString()));
        }
        return set;
    }

    /// <summary>Something of hers was sent: at least one item lies directly in the equipment sent (her pockets always do).</summary>
    private static bool Valid(GearFillRequest request)
    {
        request.Items?.RemoveAll(i => i == null);
        return request.Items != null && request.Equipment != null && request.Items.Any(i => i.ParentId == request.Equipment);
    }

    private static Item? FindGear(List<Item>? items) =>
        items?.FirstOrDefault(i => i.Template == new MongoId(GearItem.GearTemplateId));

    /// <summary>Removes everything under her gear except the pockets themselves, her dogtag and the slots left alone.</summary>
    private static HashSet<string> Clear(List<Item> items, Item gear, HashSet<string> keptSlots)
    {
        HashSet<string> doomed = Doomed(items, gear, keptSlots);
        items.RemoveAll(i => doomed.Contains(i.Id.ToString()));
        return doomed;
    }

    private static HashSet<string> Doomed(List<Item> items, Item gear, HashSet<string> keptSlots)
    {
        string gearId = gear.Id.ToString();
        string? pocketsId = items.FirstOrDefault(i => i.ParentId == gearId && i.SlotId == PocketsSlot)?.Id.ToString();
        var doomed = new HashSet<string>(items
            .Where(i => (i.ParentId == gearId && i.SlotId != PocketsSlot && i.SlotId != DogtagSlot && !keptSlots.Contains(i.SlotId ?? ""))
                || (pocketsId != null && !keptSlots.Contains(PocketsSlot) && i.ParentId == pocketsId))
            .Select(i => i.Id.ToString()));
        for (int before = -1; before != doomed.Count;)
        {
            before = doomed.Count;
            doomed.UnionWith(items.Where(i => i.ParentId != null && doomed.Contains(i.ParentId)).Select(i => i.Id.ToString()));
        }
        return doomed;
    }

    /// <summary>
    /// Her items that are insured go to the insurer as the player's lost ones do: a letter now, and the items back by
    /// mail later, less what the insurer's odds keep. Returns how many.
    /// </summary>
    private static int SendInsured(MongoId sessionId, PmcData pmc, List<Item> items, HashSet<string> hers, string? location)
    {
        if (pmc.InsuredItems == null || pmc.InsuredItems.Count == 0)
        {
            return 0;
        }
        var insuredIds = new HashSet<string>(pmc.InsuredItems.Where(i => i.ItemId != null).Select(i => i.ItemId!.Value.ToString()));
        List<Item> lost = items.Where(i => hers.Contains(i.Id.ToString()) && insuredIds.Contains(i.Id.ToString())).ToList();
        if (lost.Count == 0)
        {
            return 0;
        }
        try
        {
            var packages = _insurance.MapInsuredItemsToTrader(sessionId, lost, pmc);
            // Items the insurer never takes back (special slots, secure container) leave nothing to send.
            if (packages.Count == 0)
            {
                return 0;
            }
            _insurance.StoreGearLostInRaidToSendLater(sessionId, packages);
            _insurance.StartPostRaidInsuranceLostProcess(pmc, sessionId, string.IsNullOrEmpty(location) ? "unknown" : location);
            // A returned package is removed together with any other of the same trader, date, time (to the minute) and
            // map: the player's own if he dies in the same minute. The seconds keep hers apart.
            var lostSet = new HashSet<Item>(lost);
            foreach (var package in (_saves.GetProfile(sessionId).InsuranceList ?? []).Where(p => p.Items != null && p.Items.Any(lostSet.Contains)))
            {
                if (package.SystemData?.Time != null && package.SystemData.Time.Length <= 5)
                {
                    package.SystemData.Time += ":" + DateTime.Now.ToString("ss");
                }
            }
            return packages.Count;
        }
        catch (Exception ex)
        {
            _logger.Error($"[Escape With Pulchra] Her insured items could not go to the insurer: {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// After a save her items have new ids. An item she brought back keeps the insurance of the item of her gear it
    /// was a copy of; insurance on her old items that did not come back is dropped. Returns how many kept it.
    /// </summary>
    private static int CarryInsurance(PmcData? pmc, HashSet<string> oldIds, Dictionary<string, string> newIds, Dictionary<string, string>? originals)
    {
        if (pmc?.InsuredItems == null || pmc.InsuredItems.Count == 0)
        {
            return 0;
        }
        var newIdOfOld = new Dictionary<string, string>();
        if (originals != null)
        {
            foreach (KeyValuePair<string, string> pair in newIds)
            {
                if (originals.TryGetValue(pair.Key, out string? original) && oldIds.Contains(original))
                {
                    newIdOfOld[original] = pair.Value;
                }
            }
        }
        int kept = 0;
        foreach (InsuredItem insured in pmc.InsuredItems.ToList())
        {
            string? id = insured.ItemId?.ToString();
            if (id == null || !oldIds.Contains(id))
            {
                continue;
            }
            if (newIdOfOld.TryGetValue(id, out string? newId))
            {
                insured.ItemId = new MongoId(newId);
                kept++;
            }
            else
            {
                pmc.InsuredItems.Remove(insured);
            }
        }
        return kept;
    }

    /// <summary>
    /// A bot's items as items of her gear, with new ids; the caller adds them. Her own pockets take what its pockets
    /// held, as far as it fits when they are of another kind.
    /// </summary>
    private static List<Item> Copy(List<Item> items, Item gear, GearFillRequest request, HashSet<string> keptSlots, out Dictionary<string, string> newIds)
    {
        newIds = new Dictionary<string, string>();
        var added = new List<Item>();
        string gearId = gear.Id.ToString();
        string equipment = request.Equipment!;
        Item? pockets = items.FirstOrDefault(i => i.ParentId == gearId && i.SlotId == PocketsSlot);
        newIds[equipment] = gearId;
        var pending = new Queue<string>();
        pending.Enqueue(equipment);
        while (pending.Count > 0)
        {
            string parent = pending.Dequeue();
            foreach (Item source in request.Items!.Where(i => i.ParentId == parent))
            {
                string sourceId = source.Id.ToString();
                if (newIds.ContainsKey(sourceId) || (parent == equipment && keptSlots.Contains(source.SlotId ?? "")))
                {
                    if (!newIds.ContainsKey(sourceId) && source.SlotId != PocketsSlot)
                    {
                        _logger.Warning($"[Escape With Pulchra] {source.Template} in {source.SlotId} is not saved: her own item is still in that slot");
                    }
                    continue;
                }
                if (parent == equipment && source.SlotId == PocketsSlot && pockets != null)
                {
                    newIds[sourceId] = pockets.Id.ToString();
                    if (source.Template == pockets.Template)
                    {
                        pending.Enqueue(sourceId);
                    }
                    else
                    {
                        FillPockets(request.Items!.Where(i => i.ParentId == sourceId), pockets, added, newIds, pending);
                    }
                    continue;
                }
                if (parent == equipment && SlotsNotCopied.Contains(source.SlotId))
                {
                    continue;
                }
                AddCopy(source, newIds[parent], source.SlotId, source.Location, added, newIds, pending);
            }
        }
        return added;
    }

    private static void AddCopy(Item source, string parent, string? slot, object? location, List<Item> added, Dictionary<string, string> newIds, Queue<string> pending)
    {
        MongoId id = NewId();
        newIds[source.Id.ToString()] = id.ToString();
        added.Add(new Item { Id = id, Template = source.Template, ParentId = parent, SlotId = slot, Location = source.Location, Upd = source.Upd });
        if (!ReferenceEquals(location, source.Location))
        {
            added[^1].Location = location;
        }
        pending.Enqueue(source.Id.ToString());
    }

    /// <summary>Single-cell items only, one to a grid: other pockets have other grids, and a big item in a small grid overlaps.</summary>
    private static void FillPockets(IEnumerable<Item> sources, Item pockets, List<Item> added, Dictionary<string, string> newIds, Queue<string> pending)
    {
        var free = new Queue<string>(_templates.Items[pockets.Template].Properties?.Grids?.Select(g => g.Name ?? "") ?? []);
        foreach (Item source in sources)
        {
            var size = _templates.Items.TryGetValue(source.Template, out TemplateItem? template) ? template.Properties : null;
            if (size?.Width != 1 || size.Height != 1 || free.Count == 0)
            {
                _logger.Info($"[Escape With Pulchra] {source.Template} has no room in her pockets");
                continue;
            }
            AddCopy(source, pockets.Id.ToString(), free.Dequeue(), new ItemLocation { X = 0, Y = 0, R = ItemRotation.Horizontal }, added, newIds, pending);
        }
    }

    private static MongoId NewId() => new(Guid.NewGuid().ToString("N")[..MongoIdLength]);

    private static async Task Remove(MongoId sessionId, CancellationToken cancellationToken)
    {
        List<Item>? items = _profiles.GetPmcProfile(sessionId)?.Inventory?.Items;
        if (items == null)
        {
            return;
        }
        var template = new MongoId(GearItem.GearTemplateId);
        var doomed = new HashSet<string>();
        foreach (Item gear in items.Where(i => i.Template == template))
        {
            doomed.Add(gear.Id.ToString());
        }
        for (int before = -1; before != doomed.Count;)
        {
            before = doomed.Count;
            doomed.UnionWith(items.Where(i => i.ParentId != null && doomed.Contains(i.ParentId)).Select(i => i.Id.ToString()));
        }
        int removed = items.RemoveAll(i => doomed.Contains(i.Id.ToString()));
        await _saves.SaveProfileAsync(sessionId, cancellationToken);
        _logger.Info($"[Escape With Pulchra] Gear item removed, {removed} items");
    }
}
