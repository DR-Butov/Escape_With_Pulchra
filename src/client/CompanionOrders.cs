using System.Collections.Generic;
using System.Linq;
using System.Text;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    internal enum OrderType
    {
        Follow,
        Hold,
        Scout,
        CheckBody,
        Loot
    }

    /// <summary>The order she is carrying out, and how each order is issued and reported.</summary>
    internal static class CompanionOrders
    {
        private const float AimDistance = 150f;
        private const float BodyConeDegrees = 20f;
        private const float BodyConeRange = 80f;
        private const float BodyNearbyRange = 40f;
        private const float NavSearchRadius = 8f;
        private const int MaxListedItems = 6;
        private const float OrderPrioritySeconds = 6f;
        private const float InventoryRange = 3f;

        public static OrderType Current { get; private set; } = OrderType.Follow;

        /// <summary>Until this time a fresh order from the player overrides any fight, so she can break off on command.</summary>
        public static float PriorityUntil { get; private set; }
        public static Vector3 Target { get; private set; }
        public static Vector3 FacingDirection { get; private set; }
        public static Corpse Body { get; private set; }
        public static LootTarget Loot { get; private set; }
        public static bool IsOwnInitiative { get; private set; }

        /// <summary>When the current order was given. Kept here, so her logic being made anew does not restart its timeouts.</summary>
        public static float StartedAt { get; private set; }

        /// <summary>Changes with every order, also when the same kind of order is given again.</summary>
        public static int Serial { get; private set; }

        /// <summary>Where she should be: combat is only allowed to drag her so far from this point.</summary>
        public static Vector3 AnchorPosition =>
            Current == OrderType.Follow ? Companion.MainPlayer.Position : Target;

        public static string CurrentName
        {
            get
            {
                switch (Current)
                {
                    case OrderType.Hold: return Loc.T("state_hold");
                    case OrderType.Scout: return Loc.T("state_scout");
                    case OrderType.CheckBody: return Loc.T("state_check_body");
                    case OrderType.Loot: return Loc.T("state_loot");
                    default: return Loc.T("state_follow");
                }
            }
        }

        public static void Reset()
        {
            Current = OrderType.Follow;
            Body = null;
            PriorityUntil = 0f;
            CompanionHealthTab.ScreenOpen = false;
        }

        public static void Follow()
        {
            GivePriority();
            Set(OrderType.Follow);
            CompanionChat.Say("order_follow", 0f);
        }

        public static void Hold()
        {
            Player player = Companion.MainPlayer;
            Target = OnNavMesh(player.Position);
            FacingDirection = player.LookDirection;
            GivePriority();
            Set(OrderType.Hold);
            CompanionChat.Say("order_hold", 0f);
        }

        public static void Scout()
        {
            Target = OnNavMesh(AimPoint());
            GivePriority();
            Set(OrderType.Scout);
            CompanionChat.Say("order_scout", 0f);
        }

        public static void CheckBody()
        {
            Corpse body = FindAimedBody();
            if (body == null)
            {
                CompanionChat.Say("no_body", 0f);
                return;
            }
            Body = body;
            Target = OnNavMesh(body.transform.position);
            GivePriority();
            Set(OrderType.CheckBody);
            CompanionChat.Say("order_check_body", 0f);
        }

        public static void LootAimed()
        {
            LootTarget target = CompanionLoot.FindAimed();
            if (target == null)
            {
                CompanionChat.Say("loot_none", 0f);
                return;
            }
            StartLoot(target);
            GivePriority();
            CompanionChat.Say("order_loot", 0f);
        }

        /// <summary>Her own initiative: no announcement, and any fight or player order interrupts it.</summary>
        public static void AutoLoot(LootTarget target)
        {
            StartLoot(target);
            IsOwnInitiative = true;
        }

        /// <summary>Drops her own errand without a word when the player has moved on.</summary>
        public static void CancelOwnInitiative() => Set(OrderType.Follow);

        /// <summary>The game's own loot screen, with her equipment as the other side, so items move both ways.</summary>
        public static void OpenInventory()
        {
            Player player = Companion.MainPlayer;
            Player her = Companion.Bot.GetPlayer;
            if (Vector3.Distance(player.Position, her.Position) > InventoryRange)
            {
                CompanionChat.Say("inventory_far", 0f);
                return;
            }
            GamePlayerOwner owner = player.GetComponent<GamePlayerOwner>();
            if (owner == null)
            {
                Plugin.Log.LogError("No player owner: cannot open her inventory");
                return;
            }
            MarkEverythingKnown(player, her);
            her.InventoryController._examined = true;
            Plugin.Log.LogInfo("Opening her inventory");
            CompanionChat.Say("inventory_open", 0f);
            CompanionHealthTab.ScreenOpen = true;
            owner.ShowInventoryScreenLoot(her.InventoryController.Inventory.Equipment, () =>
            {
                CompanionHealthTab.ScreenOpen = false;
                Plugin.Log.LogInfo("Closed her inventory");
            });
        }

        /// <summary>
        /// The game treats her gear like a stranger's body: unknown items and unsearched containers refuse every
        /// move. She is handing it over herself, so the player knows all of it. Temporary-known survives items
        /// moving inside her inventory, which the address-bound known list would not.
        /// </summary>
        private static void MarkEverythingKnown(Player player, Player her)
        {
            if (!(player.InventoryController.SearchController is ActiveSearchController search))
            {
                return;
            }
            foreach (Item item in her.InventoryController.Inventory.Equipment.GetAllItems())
            {
                search.SetItemAsTemporaryKnown(item);
                search.SetItemAsKnown(item, false);
                if (item is SearchableItem searchable)
                {
                    search.SetItemAsSearched(searchable);
                }
            }
        }

        private static void StartLoot(LootTarget target)
        {
            Loot = target;
            CompanionLoot.MarkTried(target);
            IsOwnInitiative = false;
            // The same point the walkability check found, when there is one close by.
            Target = NavMesh.SamplePosition(target.Position, out NavMeshHit near, CompanionLoot.NearNavSearchRadius, NavMesh.AllAreas)
                ? near.position
                : OnNavMesh(target.Position);
            Set(OrderType.Loot);
        }

        /// <summary>Test aid: stands her in front of the camera facing the player, so her look can be checked.</summary>
        public static void DebugFacePlayer(float distance)
        {
            Player player = Companion.MainPlayer;
            Vector3 flatLook = player.LookDirection;
            flatLook.y = 0f;
            flatLook.Normalize();
            Vector3 point = OnNavMesh(player.Position + flatLook * distance);
            Companion.Bot.Mover.Teleport(point);
            Target = point;
            FacingDirection = -flatLook;
            Set(OrderType.Hold);
        }

        public static void ReportStatus()
        {
            BotOwner bot = Companion.Bot;
            CompanionChat.Say("status", 0f,
                ("hp", HealthPercent(bot.GetPlayer)),
                ("ammo", bot.GetPlayer.HandsController?.Item is Weapon weapon ? weapon.GetCurrentMagazineCount().ToString() : Loc.T("no_weapon")),
                ("order", CurrentName),
                ("visible", VisibleEnemies(bot).Count()));
        }

        /// <summary>Called by the order logic when she has arrived and looked around.</summary>
        public static void CompleteArrival()
        {
            if (Current == OrderType.Scout)
            {
                int visible = VisibleEnemies(Companion.Bot).Count();
                if (visible > 0)
                {
                    CompanionChat.Say("scout_contact", 0f, ("count", visible));
                }
                else
                {
                    CompanionChat.Say("scout_clear", 0f);
                }
            }
            else if (Current == OrderType.CheckBody)
            {
                string items = DescribeBody(Body);
                if (items == null)
                {
                    CompanionChat.Say("body_empty", 0f);
                }
                else
                {
                    CompanionChat.Say("body_report", 0f, ("items", items));
                }
            }
            else if (Current == OrderType.Loot)
            {
                CompanionLoot.TakeFrom(Loot, Companion.Bot);
            }
            Set(OrderType.Follow);
        }

        public static void Abort(string lineGroup)
        {
            CompanionChat.Say(lineGroup, 0f);
            Set(OrderType.Follow);
        }

        public static int HealthPercent(Player player)
        {
            var health = player.HealthController.GetBodyPartHealth(EBodyPart.Common);
            return health.Maximum <= 0f ? 0 : Mathf.RoundToInt(100f * health.Current / health.Maximum);
        }

        public static IEnumerable<EnemyInfo> VisibleEnemies(BotOwner bot) =>
            bot.EnemiesController.EnemyInfos.Values.Where(e => e.IsVisible && e.Person?.HealthController?.IsAlive == true);

        private static void GivePriority()
        {
            PriorityUntil = Time.time + OrderPrioritySeconds;
        }

        private static void Set(OrderType order)
        {
            Current = order;
            StartedAt = Time.time;
            Serial++;
            Plugin.Log.LogInfo($"Order: {order} target={Target}");
        }

        private static Vector3 AimPoint()
        {
            Transform camera = Camera.main.transform;
            return Physics.Raycast(camera.position, camera.forward, out RaycastHit hit, AimDistance, LayersMaskController.HighPolyWithTerrainMask)
                ? hit.point
                : camera.position + camera.forward * AimDistance;
        }

        private static Vector3 OnNavMesh(Vector3 point) =>
            NavMesh.SamplePosition(point, out NavMeshHit hit, NavSearchRadius, NavMesh.AllAreas) ? hit.position : point;

        private static Corpse FindAimedBody()
        {
            Transform camera = Camera.main.transform;
            Corpse aimed = null;
            Corpse nearby = null;
            float bestAngle = BodyConeDegrees;
            float bestDistance = BodyNearbyRange;
            foreach (LootItem loot in Singleton<GameWorld>.Instance.LootItems.GetValuesEnumerator())
            {
                if (!(loot is Corpse corpse))
                {
                    continue;
                }
                Vector3 toBody = corpse.transform.position - camera.position;
                float distance = toBody.magnitude;
                float angle = Vector3.Angle(camera.forward, toBody);
                if (distance <= BodyConeRange && angle < bestAngle)
                {
                    bestAngle = angle;
                    aimed = corpse;
                }
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    nearby = corpse;
                }
            }
            return aimed ?? nearby;
        }

        /// <summary>Weapons by name, then magazines, ammo and meds, in plain Russian. Null when nothing is worth mentioning.</summary>
        private static string DescribeBody(Corpse body)
        {
            if (body == null || body.Item == null)
            {
                return null;
            }
            var parts = new List<string>();
            int magazines = 0;
            int rounds = 0;
            List<Item> lootable = LootableItems(body);
            foreach (Item item in lootable)
            {
                if (item is Weapon)
                {
                    parts.Add(item.ShortName.Localized());
                }
            }
            foreach (Item item in lootable)
            {
                if (item is Magazine &&!(item.Parent?.Container?.ParentItem is Weapon))
                {
                    magazines++;
                }
                else if (item is Ammo && !(item.Parent?.Container?.ParentItem is Magazine) && !(item.Parent?.Container?.ParentItem is Weapon))
                {
                    rounds += item.StackObjectsCount;
                }
            }
            if (magazines > 0)
            {
                parts.Add(Loc.Count(magazines, "count_magazines"));
            }
            if (rounds > 0)
            {
                parts.Add(Loc.Count(rounds, "count_rounds"));
            }
            foreach (Item item in lootable)
            {
                if (item is Meds)
                {
                    parts.Add(item.ShortName.Localized());
                }
            }
            if (parts.Count == 0)
            {
                return null;
            }
            return Loc.List(parts.Take(MaxListedItems).ToList());
        }

        /// <summary>Everything on the body except the secure container, which a looter cannot open.</summary>
        private static List<Item> LootableItems(Corpse body)
        {
            var hidden = new HashSet<Item>();
            if (body.Item is InventoryEquipment equipment)
            {
                Item secure = equipment.GetSlot(EquipmentSlot.SecuredContainer)?.ContainedItem;
                if (secure != null)
                {
                    hidden.UnionWith(secure.GetAllItems());
                }
            }
            return body.Item.GetAllItems().Where(item => !hidden.Contains(item)).ToList();
        }

    }
}
