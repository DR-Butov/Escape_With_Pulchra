# MODLOG: repeated failures and what changed because of them

Per CLAUDE.md: when one error repeats three times, the facts go here and the approach changes.

## 2026-11-11: world-space spring bones for hair, coat and tail (0.37.0 to 0.38.1)

**Tried.** A verlet spring per bone in world space (tail point with momentum, pull to pose, gravity), with sphere colliders, angle limits, a back plane for hair, and carrying the points with the root and later with the chain's bone. Nine versions in one day.

**Seen in game.**
- The tail's end trembled finely all the time, also standing. It got better, never gone.
- The back braid stayed inside her back in every version.
- In 0.38.0 the front hair lost its motion.

**Facts found.**
- The braid (`F` chain, 15 bones) is skinned to the head. In the exported rest pose it lies only 1 to 6 cm behind her back's surface, with its own thickness. It touched her back before any physics, and any head tilt or spine bend drives it in.
- The pelvis moves against the body root (breathing, smoothed height, IK), and world-space points read that as motion.
- Short hair bones near the head carry hair hanging far below their ends.
- Her mesh is unreadable after upload, so a runtime measurement of hair reach silently did nothing.

**Why it failed.** Collision and world-space inertia were used to fix what is really a skinning problem (the braid bound to the head) and a frame-of-reference problem (motion that is not the body's). Each fix moved the problem.

**Changed approach.** Reverted to 0.36.2 (as 0.39.0). Next try, in two separate steps:
1. Fix the braid in the export: its lower part hangs from her spine, not her head, so it follows her back with no physics.
2. Secondary motion as small damped angular springs in each chain's parent space, driven by that bone's own motion, with no world positions and no colliders.

## 2026-11-13: third design for hair, coat and tail (0.41.0)

**Second try's state.** 0.40.0-0.40.1 (angular springs driven by the support bone's acceleration) were installed but never confirmed; the user's last word was that the coat hangs in the air. The user asked to remove it and start again.

**What changes against both earlier tries.**
- Points live in her body's space, not the world (try 1) and not as angle offsets with no positions (try 2), so collisions are possible again without world precision or steady-motion drag.
- Inertia comes from one smoothed differentiation of her root's travel, not two differentiations of bone positions.
- The braid's real problem is measured: its rest pose is up to 1.6 cm inside her back. Capsules from the mesh push it out; nothing else rests inside one.
- The log counts frames where her pelvis did not move, to test the stepped-animation suspicion behind the trembling tail.

If the tail trembles again or the braid still shows through, stop and look at these counts before changing values.

### 0.41.0 in game: failed (2026-11-13)

**Seen.** The user: the tail and hair twitch all the time; a screenshot shows the braid thrown up over her shoulder to the front.

**Log facts** (`Physics on Player`, every 10 s, raid):
- Points were pushed out of a capsule and held at an angle limit in every single frame (e.g. 624 of 624).
- The coat sat at its 60-degree limit all the time, early on 116-122 degrees from its pose (pushes act after the limit).
- The braid stood 21-78 degrees from its pose; the tail mostly at its 12-degree limit, at times 29-46.
- Her pelvis moved against her body in nearly every frame (still in 0-3 of ~570 after the first minute): the game animates her every frame, so stepped animation is not the cause.
- Her body acceleration read 0.0 at every log line.

**Why, as far as known.** The capsules were placed from the rest pose. In game, with her torso twisted to hold a weapon and arms raised, they cut through where the coat, braid and tail rest, so collision and the angle limit fight each other every frame: the push throws a point past the limit, the limit pulls it back into the capsule. Which capsule pushes which part was not logged.

**Rule hit.** This is the third design that failed the same way (twitching, braid wrong). Next: no more values guessed blind. Record her real bone motion in a raid and run the solver offline against it, measuring jitter and pushes per capsule, before anything is installed again.

### Record and offline lab (2026-11-13), leading to 0.42.0

The user recorded 180 s of her in a raid (F6). Replaying 0.41.0 on it reproduces the game's log line for line, so the lab can be trusted. Found:
- **Stepped animation.** Her bones stand still for frames, then jump (pelvis p99 6.4 degrees a frame); her root moves 0-18 cm a frame; frame times 5-39 ms. This, not the values, is why every spring design trembled: anything tied to such a support kicks. The earlier "pelvis still in N frames" log count had pointed at it.
- **Inertia from root motion** read 100-600 m/s² from those steps.
- **Head-carried braid** 10-14 cm inside her torso in 60-70% of frames when she aims; the backpack capsule also swallowed the braid and coat.
- **Long chains whip**: any point-per-link model of the 21-link tail or 15-link braid jittered at p99 30-100 mm.
- **Hard capsule pushes** on her stepped legs threw the tail; a soft force does not.

**Approach now.** Anchor-space chains with inertia from a smoothed anchor, fixed 1/90 s steps with interpolation, one pendulum for each long chain, the braid laid between head and chest first, soft pushes. Every change is measured in the lab before it is installed. Results: `docs/Secondary Motion.md`.
