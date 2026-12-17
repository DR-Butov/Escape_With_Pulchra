using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services.Modding.Custom;

namespace PulchraServer;

/// <summary>
/// Burnice's glasses: a clone of the ESS "Crossbow" with the same properties, sold by Ragman at loyalty level 1 for
/// 5,000 roubles (the user, 2026-12-02). The game builds them from the Crossbow's model; the client plugin puts her
/// mesh and texture on it (BerniGlasses.cs).
/// </summary>
[Injectable(InjectionType.Transient, int.MaxValue, TypePriority = 100002)]
public class BerniGlasses(CustomItemService customItems, TradersTable traders, ISptLogger<BerniGlasses> logger) : IOnLoad
{
    public const string TemplateId = "70756c6368726100006b6968"; // the client plugin looks for this id
    private const string OfferId = "70756c6368726100006b6969";
    private const string CrossbowId = "5d5fca1ea4b93635fd598c07";
    private const string EyewearParentId = "5448e5724bdc2ddf718b4568";
    private const string EyewearHandbookId = "5b47574386f77428ca22b331";
    private const string RagmanId = "5ac3b934156ae10c4430e83c";
    private const string RoublesId = "5449016a4bdc2d6f028b456f";
    private const int Price = 5000;
    private const int LoyaltyLevel = 1;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var result = customItems.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = new MongoId(CrossbowId),
            ParentId = new MongoId(EyewearParentId),
            NewId = new MongoId(TemplateId),
            NewItemName = "pulchra_berni_glasses",
            HandbookParentId = EyewearHandbookId,
            HandbookPriceRoubles = Price,
            FleaPriceRoubles = Price,
            AddToHandbook = true,
            AddToFleaPriceDb = true,
            Locales = new Dictionary<string, LocaleDetails>
            {
                // The first locale stands in for languages without one.
                ["en"] = new()
                {
                    Name = "Burnice's glasses",
                    ShortName = "Burnice",
                    Description = "A copy of the sunglasses of a certain \"Burnice White\". You do not know who that is, but they look stylish. You even feel like setting something on fire."
                },
                ["ru"] = new()
                {
                    Name = "Очки Бёрнис",
                    ShortName = "Бёрнис",
                    Description = "Копия солнцезащитных очков некой \"Бёрнис Уайт\". Вы не знаете, кто это, но выглядят они стильно. Даже захотелось что-нибудь поджечь."
                }
            }
        });
        if (result.Success != true)
        {
            logger.Error($"[Escape With Pulchra] Could not create Burnice's glasses: {string.Join("; ", result.Errors ?? [])}");
            return Task.CompletedTask;
        }
        AddOffer();
        return Task.CompletedTask;
    }

    private void AddOffer()
    {
        TraderAssort? assort = traders.GetTrader(new MongoId(RagmanId))?.Assort;
        if (assort == null)
        {
            logger.Error("[Escape With Pulchra] Ragman not found: Burnice's glasses are not sold");
            return;
        }
        var offer = new MongoId(OfferId);
        if (assort.Items.Any(i => i.Id == offer))
        {
            return;
        }
        assort.Items.Add(new Item
        {
            Id = offer,
            Template = new MongoId(TemplateId),
            ParentId = "hideout",
            SlotId = "hideout",
            Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 9999999 }
        });
        assort.BarterScheme[offer] = [[new BarterScheme { Count = Price, Template = new MongoId(RoublesId) }]];
        assort.LoyalLevelItems[offer] = LoyaltyLevel;
        logger.Info($"[Escape With Pulchra] Burnice's glasses: sold by Ragman at level {LoyaltyLevel} for {Price} roubles");
    }
}
