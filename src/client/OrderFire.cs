using EFT;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her shooting while an order has control. The order still moves her; this only aims and pulls the trigger at the
    /// nearest enemy she can see and shoot, through the game's own aiming (<c>BotAimingData</c>: it turns her itself
    /// while SAIN has no active layer, which <see cref="SainControl"/> makes sure of) and <c>ShootData.Shoot</c>
    /// (with SAIN loaded its rate-of-fire patch fires instead). She does not sprint while engaging, since a bot cannot
    /// aim while sprinting.
    /// </summary>
    internal class OrderFire
    {
        private const float FireRange = 150f;
        private const float TargetCheckSeconds = 0.25f;
        private const float PlayerClearance = 1f; // metres between the line of fire and the player's body
        private const float PlayerChestHeight = 1.2f;
        private const float PlayerInWayVoiceCooldownSeconds = 20f;
        private const float LogSeconds = 3f;
        private const float WeaponChangeSeconds = 2f;
        // Seen and lost for a moment (a branch, a frame of SAIN's vision) is not lost: dropping the target cleared the
        // aim each time, and at 22 m she never finished aiming (log, 2026-11-27).
        private const float LostGraceSeconds = 1.5f;
        // The line of fire is checked from past her own body (as the game does), as wide as a shoulder's reach.
        private const float LineStart = 0.6f;
        private const float LineRadius = 0.25f;
        private static readonly RaycastHit[] LineHits = new RaycastHit[16];

        private readonly BotOwner _bot;
        private EnemyInfo _target;
        private float _nextTargetCheckAt;
        private float _nextLogAt;
        private bool _blockedByPlayer;
        private bool _playerBlocked;
        private float _nextWeaponChangeAt;
        private float _shootableAt;

        public OrderFire(BotOwner bot)
        {
            _bot = bot;
        }

        /// <summary>True while she has a target: the order must not sprint her or turn her look.</summary>
        public bool Engaged => _target != null;

        /// <summary>Called every frame of the order's logic, after the order has moved her.</summary>
        public void Update()
        {
            if (Time.time >= _nextTargetCheckAt)
            {
                _nextTargetCheckAt = Time.time + TargetCheckSeconds;
                EnemyInfo target = ReadyToFire() ? PickTarget() : null;
                if (target != _target)
                {
                    if (target == null)
                    {
                        Plugin.Log.LogInfo($"Order fire: stopped, target {_target?.Nickname} gone, order={CompanionOrders.Current}");
                        Release();
                    }
                    else
                    {
                        _shootableAt = Time.time;
                        Plugin.Log.LogInfo($"Order fire: at {target.Nickname}, {Vector3.Distance(_bot.Position, target.CurrPosition):F0} m, order={CompanionOrders.Current}");
                    }
                    _target = target;
                }
            }
            if (_target == null)
            {
                return;
            }
            try
            {
                Aim();
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Order fire failed, target dropped: {ex}");
                Release();
                _target = null;
            }
        }

        /// <summary>Lets go of the trigger and the aim, when the order's logic stops or she loses her target.</summary>
        public void Release()
        {
            _bot.ShootData?.EndShoot();
            _bot.AimingManager?.CurrentAiming?.LoseTarget();
            _target = null;
        }

        /// <summary>
        /// A firearm in hands with rounds, or a reload under way. Otherwise she is not engaged, so the order turns and
        /// sprints her as usual. A knife in hands is swapped for a gun: SAIN's Shoot patch skips the game's own swap.
        /// </summary>
        private bool ReadyToFire()
        {
            BotWeaponManager weapons = _bot.WeaponManager;
            if (weapons == null || _bot.Medecine.Using || CompanionMeds.Busy || _bot.AimingManager?.CurrentAiming == null)
            {
                return false;
            }
            if (weapons.IsMelee)
            {
                if (Time.time >= _nextWeaponChangeAt)
                {
                    _nextWeaponChangeAt = Time.time + WeaponChangeSeconds;
                    weapons.Selector.TryChangeWeapon();
                }
                return false;
            }
            if (weapons.Reload.Reloading || weapons.HaveBullets)
            {
                return true;
            }
            // An empty magazine: a reload starts if she has one; without one there is nothing to shoot with.
            return weapons.Reload.TryReload() || weapons.Reload.Reloading;
        }

        /// <summary>The nearest living enemy she sees and could hit; the current one is kept while that holds.</summary>
        private EnemyInfo PickTarget()
        {
            if (_target != null && Shootable(_target, out _))
            {
                _shootableAt = Time.time;
                return _target;
            }
            if (_target != null && _target.Person?.HealthController?.IsAlive == true && Time.time - _shootableAt < LostGraceSeconds)
            {
                return _target;
            }
            EnemyInfo best = null;
            float bestDistance = float.MaxValue;
            foreach (EnemyInfo enemy in _bot.EnemiesController.EnemyInfos.Values)
            {
                if (Shootable(enemy, out float distance) && distance < bestDistance)
                {
                    best = enemy;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private bool Shootable(EnemyInfo enemy, out float distance)
        {
            distance = float.MaxValue;
            if (enemy?.Person?.HealthController?.IsAlive != true || !enemy.IsVisible || !enemy.CanShoot)
            {
                return false;
            }
            distance = Vector3.Distance(_bot.Position, enemy.CurrPosition);
            return distance <= FireRange;
        }

        private void Aim()
        {
            BotWeaponManager weapons = _bot.WeaponManager;
            if (_target.Person?.HealthController?.IsAlive != true)
            {
                _bot.ShootData.EndShoot();
                return;
            }
            _bot.Sprint(false);
            IBotAiming aiming = _bot.AimingManager.CurrentAiming;
            Vector3 point = _target.GetPartToShoot();
            aiming.SetTarget(point);
            aiming.NodeUpdate();
            // Out of sight for a moment: she keeps her aim on it, but no rounds at the wall.
            if (!Shootable(_target, out _))
            {
                _bot.ShootData.EndShoot();
                return;
            }
            // While reloading she keeps the target in her sights; the next tick drops it if no reload started.
            if (weapons.Reload.Reloading || !weapons.HaveBullets)
            {
                _bot.ShootData.EndShoot();
                return;
            }
            Vector3 from = _bot.WeaponRoot.position;
            bool playerBlocks = PlayerInTheWay(from, point);
            bool blocked = playerBlocks || FriendInTheWay(from, point);
            if (blocked != _blockedByPlayer)
            {
                _blockedByPlayer = blocked;
                if (blocked)
                {
                    Plugin.Log.LogInfo("Order fire: holding, a friend is in the line of fire");
                }
            }
            // The player stepping in, even where another friend was already in the way.
            if (playerBlocks && !_playerBlocked)
            {
                CompanionVoice.Play("player_in_way", PlayerInWayVoiceCooldownSeconds);
            }
            _playerBlocked = playerBlocks;
            if (blocked)
            {
                _bot.ShootData.EndShoot();
                return;
            }
            if (aiming.IsReady && !_bot.ShootData.Shooting && _bot.ShootData.Shoot())
            {
                _target.SetLastShootTime();
                if (Time.time >= _nextLogAt)
                {
                    _nextLogAt = Time.time + LogSeconds;
                    Plugin.Log.LogInfo($"Order fire: shot at {_target.Nickname}, {Vector3.Distance(_bot.Position, _target.CurrPosition):F0} m, rounds {weapons.Reload.BulletCount}");
                }
            }
        }

        /// <summary>
        /// The first player on the line of fire is neither her target nor another enemy of hers. Not the game's
        /// CheckFriendlyFire: it takes anyone of her side but her GoalEnemy for a friend, and her target here is often
        /// another enemy than that, such as a PMC of the player's side.
        /// </summary>
        private bool FriendInTheWay(Vector3 from, Vector3 to)
        {
            // Not ShootData.GetHittedPlayer: its sphere cast keeps one hit, not the nearest, so with the target also on
            // the line a friend before it was missed. All hits here, the nearest player decides.
            Vector3 line = to - from;
            float length = line.magnitude;
            if (length <= LineStart)
            {
                return false;
            }
            Vector3 direction = line / length;
            int count = Physics.SphereCastNonAlloc(new Ray(from + direction * LineStart, direction), LineRadius, LineHits,
                length - LineStart, LayersMaskController.PlayerMask);
            Player nearest = null;
            float nearestDistance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = LineHits[i];
                Player player = hit.collider != null ? _bot.ShootData.GetPlayerByCollider(hit.collider) : null;
                if (player != null && player.Id != _bot.Id && hit.distance < nearestDistance)
                {
                    nearest = player;
                    nearestDistance = hit.distance;
                }
            }
            if (nearest == null || ReferenceEquals(nearest, _target.Person))
            {
                return false;
            }
            // Another enemy of hers nearer on the line is fair to hit; anyone else is a friend or a bystander.
            return !_bot.EnemiesController.EnemyInfos.ContainsKey(nearest);
        }

        /// <summary>The player's body closer than the target and within a metre of the line of fire.</summary>
        private static bool PlayerInTheWay(Vector3 from, Vector3 to)
        {
            Player player = Companion.MainPlayer;
            if (player == null)
            {
                return false;
            }
            Vector3 line = to - from;
            float length = line.magnitude;
            if (length < 0.01f)
            {
                return false;
            }
            Vector3 chest = player.Position + Vector3.up * PlayerChestHeight;
            float along = Vector3.Dot(chest - from, line / length);
            if (along < 0f || along > length)
            {
                return false;
            }
            return Vector3.Distance(from + line / length * along, chest) < PlayerClearance;
        }
    }
}
