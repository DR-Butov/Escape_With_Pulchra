using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Petting her in the hideout. A capsule on the game's interactive layer goes with her, so looking at her from close
    /// by brings up the game's own action menu with "Pet"; she then stops, turns to the player, plays the user's
    /// petting clip (Pulchra_Gets_Pet, in place) with her eyes closed (the "pet" expression of hideout_face.json, which
    /// also names its voice, her purr, once there is one), and goes back to wandering. The game finds the object under
    /// the crosshair by a ray on the interactive layer and takes the InteractableObject above the collider hit.
    /// </summary>
    internal class HideoutPet : InteractableObject
    {
        public const string Expression = "pet";
        private const float Radius = 0.3f;
        private const float Height = 1.6f;

        private HideoutWander _wander;
        private HideoutFace _face;
        private List<HideoutAnimation.Clip> _set;
        private Collider _collider;

        public static HideoutPet Attach(GameObject her, HideoutWander wander, HideoutFace face, HideoutAnimation.Clip clip)
        {
            if (clip == null)
            {
                Plugin.Log.LogInfo($"Hideout: no clip '{HideoutAnimation.PetClip}', she cannot be petted");
                return null;
            }
            var target = new GameObject("PulchraPetTarget") { layer = LayersMaskController.InteractiveLayer };
            target.transform.SetParent(her.transform, false);
            var capsule = target.AddComponent<CapsuleCollider>();
            capsule.radius = Radius;
            capsule.height = Height;
            capsule.center = new Vector3(0f, Height / 2f, 0f);
            // Only for the interaction ray, so she does not push the player about: a trigger, when the game's rays see
            // triggers (its ray takes the project's setting); otherwise solid, or the ray would pass through her.
            capsule.isTrigger = Physics.queriesHitTriggers;
            var pet = target.AddComponent<HideoutPet>();
            pet._collider = capsule;
            pet._wander = wander;
            pet._face = face;
            pet._set = new List<HideoutAnimation.Clip> { clip };
            Plugin.Log.LogInfo($"Hideout: she can be petted ({clip.Name}, {HideoutClipPlayer.Duration(clip):F1} s)");
            return pet;
        }

        public bool CanPet => _wander != null && _wander.Pettable;

        // Busy at a spot or the range, she is no target at all, so the menu of the area she works at shows instead of
        // hers (the game asks the object under the crosshair first). Each change tells the game to rebuild the menu.
        private void Update()
        {
            bool can = CanPet;
            if (_collider != null && _collider.enabled != can)
            {
                _collider.enabled = can;
                SetStateUpdateTime();
            }
        }

        public void Pet(Player player)
        {
            if (player == null || _wander == null)
            {
                return;
            }
            _wander.Pet(player.Position, _set, () => _face?.React(Expression, null, true));
        }
    }

    /// <summary>The game's hideout action menu for her: one action, greyed out while she is busy.</summary>
    [HarmonyPatch]
    internal static class HideoutPetPatch
    {
        [HarmonyPatch(typeof(InteractionContextHelper), nameof(InteractionContextHelper.GetAvailableHideoutActions))]
        [HarmonyPrefix]
        private static bool Actions(ref AvailableInteractionState __result, HideoutPlayerOwner owner, IInteractive interactive)
        {
            if (!(interactive is HideoutPet pet))
            {
                return true;
            }
            __result = new AvailableInteractionState
            {
                Actions = new List<InteractionAction>
                {
                    new InteractionAction
                    {
                        Name = Loc.T("hideout_pet"),
                        Disabled = !pet.CanPet,
                        Action = () =>
                        {
                            pet.Pet(owner.Player);
                            // The player's hand reaches out as for a container.
                            owner.Player.SetInteractInHands(EInteraction.ContainerOpenDefault);
                            owner.ClearInteractionState();
                        }
                    }
                }
            };
            return false;
        }
    }
}
