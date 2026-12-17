using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace PulchraCompanion
{
    /// <summary>A corpse or an unlocked container she can search.</summary>
    internal class LootTarget
    {
        public int Id;
        public Vector3 Position;
        public CompoundItem Root;
        public bool IsBody;
    }

    /// <summary>
    /// Takes valuables from bodies and containers. What she takes stays in her inventory: the player moves it over
    /// through the shared inventory screen, or loots her body.
    /// </summary>
    internal static class CompanionLoot
    {
        private const float AimConeDegrees = 20f;
        private const float AimRange = 80f;
        private const float NearbyRange = 40f;
        private const float AutoCheckIntervalSeconds = 5f;
        private const float AutoQuietSeconds = 10f;
        private const float AutoRangeFromHer = 15f;
        private const float AutoRangeFromPlayer = 25f;
        private const float AutoMaxHeightDifference = 2.5f;
        public const float NearNavSearchRadius = 2.5f;
        private const int MaxItemsPerSearch = 8;
        private const int MaxFailuresBeforeFull = 3;
        private const int MaxNamedItems = 3;

        private static readonly HashSet<int> _searched = new HashSet<int>();
        private static LootableContainer[] _containers;
        private static float _nextAutoCheckAt;
        private static float _lastEnemySeenAt;

        public static void Reset()
        {
            _searched.Clear();
            _containers = null;
            _nextAutoCheckAt = 0f;
            _lastEnemySeenAt = 0f;
        }

        /// <summary>The target the player is looking at, otherwise the nearest one.</summary>
        public static LootTarget FindAimed()
        {
            Transform camera = Camera.main.transform;
            LootTarget aimed = null;
            LootTarget nearby = null;
            float bestAngle = AimConeDegrees;
            float bestDistance = NearbyRange;
            foreach (LootTarget target in AllTargets())
            {
                Vector3 toTarget = target.Position - camera.position;
                float distance = toTarget.magnitude;
                float angle = Vector3.Angle(camera.forward, toTarget);
                if (distance <= AimRange && angle < bestAngle)
                {
                    bestAngle = angle;
                    aimed = target;
                }
                // Pointed at, she searches again what she has tried; picked for her, she does not.
                if (distance < bestDistance && !_searched.Contains(target.Id))
                {
                    bestDistance = distance;
                    nearby = target;
                }
            }
            return aimed ?? nearby;
        }

        /// <summary>When things are quiet, sends her to anything worth searching close to both of them.</summary>
        public static void UpdateAutoLoot(BotOwner bot, Player player)
        {
            if (CompanionOrders.VisibleEnemies(bot).Any())
            {
                _lastEnemySeenAt = Time.time;
            }
            // Not while she treats herself: an inventory action during it stops the medicine short (MedEffect).
            if (!Plugin.AutoLoot.Value || CompanionMeds.Busy || CompanionOrders.Current != OrderType.Follow
                || Time.time < _nextAutoCheckAt || Time.time - _lastEnemySeenAt < AutoQuietSeconds)
            {
                return;
            }
            _nextAutoCheckAt = Time.time + AutoCheckIntervalSeconds;

            LootTarget best = null;
            float bestDistance = AutoRangeFromHer;
            foreach (LootTarget target in AllTargets())
            {
                float fromHer = Vector3.Distance(bot.Position, target.Position);
                if (fromHer < bestDistance && !_searched.Contains(target.Id) && Vector3.Distance(player.Position, target.Position) < AutoRangeFromPlayer
                    && CanWalkTo(bot, target) && HasAnythingToTake(target))
                {
                    bestDistance = fromHer;
                    best = target;
                }
            }
            if (best != null)
            {
                CompanionOrders.AutoLoot(best);
            }
        }

        /// <summary>On her own she tries once only: a target she cannot reach must not pull her back again and again.</summary>
        public static void MarkTried(LootTarget target) => _searched.Add(target.Id);

        /// <summary>Containers on another floor are close in a straight line but can be a long way on foot.</summary>
        private static bool CanWalkTo(BotOwner bot, LootTarget target)
        {
            if (Mathf.Abs(target.Position.y - bot.Position.y) > AutoMaxHeightDifference
                || !NavMesh.SamplePosition(target.Position, out NavMeshHit hit, NearNavSearchRadius, NavMesh.AllAreas))
            {
                return false;
            }
            var path = new NavMeshPath();
            return NavMesh.CalculatePath(bot.Position, hit.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
        }

        public static async void TakeFrom(LootTarget target, BotOwner bot)
        {
            try
            {
                InventoryController inventory = bot.GetPlayer.InventoryController;
                var names = new List<string>();
                int failures = 0;
                bool full = false;
                foreach (Item item in ItemsWorthTaking(target).Take(MaxItemsPerSearch))
                {
                    var place = ItemManipulator.QuickFindAppropriatePlace(
                        item, inventory, new[] { inventory.Inventory.Equipment }, ItemManipulator.EMoveItemOrder.PickUp, simulate: true);
                    if (!place.Succeeded)
                    {
                        if (++failures >= MaxFailuresBeforeFull)
                        {
                            full = true;
                            break;
                        }
                        continue;
                    }
                    IResult result = await inventory.TryRunNetworkTransaction(place);
                    if (result.Succeed)
                    {
                        names.Add(item.ShortName.Localized());
                    }
                }
                Plugin.Log.LogInfo($"Looted {names.Count} from {(target.IsBody ? "body" : "container")}: {string.Join(", ", names)}; full={full}");
                ReportTaken(names, full);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Looting failed: {ex}");
            }
        }

        public static void ToggleAutoLoot()
        {
            Plugin.AutoLoot.Value = !Plugin.AutoLoot.Value;
            CompanionChat.Say(Plugin.AutoLoot.Value ? "autoloot_on" : "autoloot_off", 0f);
        }

        private static void ReportTaken(List<string> names, bool full)
        {
            if (names.Count == 0)
            {
                CompanionChat.Say(full ? "loot_full" : "loot_empty", 0f);
                return;
            }
            string listed = string.Join(", ", names.Take(MaxNamedItems));
            int rest = names.Count - MaxNamedItems;
            if (rest > 0)
            {
                listed += Loc.T("and_more", ("count", rest));
            }
            CompanionChat.Say("loot_taken", 0f, ("items", listed));
            if (full)
            {
                CompanionChat.Say("loot_full", 0f);
            }
        }

        private static IEnumerable<LootTarget> AllTargets()
        {
            foreach (LootItem loot in Singleton<GameWorld>.Instance.LootItems.GetValuesEnumerator())
            {
                if (loot is Corpse corpse && corpse.Item is CompoundItem root)
                {
                    yield return new LootTarget { Id = corpse.GetInstanceID(), Position = corpse.transform.position, Root = root, IsBody = true };
                }
            }

            if (_containers == null)
            {
                _containers = Object.FindObjectsOfType<LootableContainer>();
            }
            foreach (LootableContainer container in _containers)
            {
                if (container != null && container.DoorState != EDoorState.Locked
                    && container.ItemOwner?.RootItem is CompoundItem root)
                {
                    yield return new LootTarget { Id = container.GetInstanceID(), Position = container.transform.position, Root = root };
                }
            }
        }

        private static bool HasAnythingToTake(LootTarget target) => ItemsWorthTaking(target).Any();

        /// <summary>
        /// The most valuable loose items: what lies in the target's own grids, or in a body's rig, pockets and
        /// backpack. Worn gear, weapons and anything inside another loose container move with their parent.
        /// </summary>
        private static IEnumerable<Item> ItemsWorthTaking(LootTarget target)
        {
            var hidden = new HashSet<Item>();
            if (target.Root is InventoryEquipment equipment)
            {
                Item secure = equipment.GetSlot(EquipmentSlot.SecuredContainer)?.ContainedItem;
                if (secure != null)
                {
                    hidden.UnionWith(secure.GetAllItems());
                }
            }
            return target.Root.GetAllItems()
                .Where(item => item != target.Root && !hidden.Contains(item) && IsLooseIn(item, target.Root))
                .OrderByDescending(item => item.Template.CreditsPrice);
        }

        private static bool IsLooseIn(Item item, CompoundItem root)
        {
            if (!(item.CurrentAddress?.Container is Grid) || !(item.CurrentAddress.Container.ParentItem is Item parent))
            {
                return false;
            }
            return parent == root || parent.CurrentAddress?.Container is Slot;
        }
    }
}
