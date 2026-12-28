# Project DNU — Combat and weapon equipment design
Date: 2026-12-28. Design specification, not an implementation report.

## 1. Philosophy
Combine Monster Hunter World weapon weight, hitstop and commitment; Elden Ring directional dodging, buffering and recovery; Sekiro blocking, parrying and posture. Player intentions determine actions. Enemy detection never forces drawing or combat posture. No manual combat-mode toggle. Committed actions and enemy-imposed reactions may restrict control.

## 2. Equipment lifecycle
Unequipped: inventory only. Equipped/stowed: weapon visibly attached to holder, normal locomotion. Drawn/relaxed: weapon held casually, weapon-carrying locomotion. Drawn/combat-ready: fighting guard and combat locomotion.
No scabbards. Automatically spawn appropriate visual leather belts, frogs, loops or harnesses when equipping. No independent purchase, crafting, inventory slot, weight, price, stats or durability. Empty holder remains when weapon drawn; replace holder when changing weapons; remove both on unequip; dropping produces weapon item only.
Proposed holders: dagger waist; shortsword left hip frog; longsword angled left hip holder; greatsword back harness; axe hip loop; warhammer reinforced hip loop; spear back harness; bow shoulder/back strap; shield back harness. Configure per weapon to avoid clipping.
Weapon definitions include model and holder prefabs, attachment bones, resting and hand position/rotation offsets, draw/stow and combat animation references, damage, reach, stamina, posture, displacement, hitstop, timing and defense properties. Data-driven reusable controller.

## 3. Inputs
| Input | Action |
|---|---|
| WASD / mouse | Movement / camera |
| Tap LMB | Light attack / combo |
| Hold LMB | Heavy attack |
| Hold RMB | Block |
| Timed RMB press | Parry |
| R (proposed) | Draw/stow |
| MMB (proposed) | Lock/unlock target |
| Shift | Sprint |
| Dodge | Binding TBD; preserve existing jump/crouch controls |

R controls weapon handling, MMB targeting; neither required to attack. No enemy-triggered drawing. Holding LMB rather than modifier is approved. Variable heavy charging undecided.

## 4. Animation lifecycle
Three distinct entry clips:
- QuickDraw: fast aggressive draw flowing directly into LightAttack01; bypass EnterCombat and CombatIdle.
- NormalDraw: controlled retrieval to relaxed drawn idle, no attack.
- EnterCombat: existing approved guard transition, triggered by voluntary lock-on with drawn weapon.
Two distinct exit clips: ExitCombat lowers guard to relaxed drawn posture; StowWeapon physically returns weapon to holder.
Stowed + attack -> QuickDraw -> attack -> recovery -> CombatIdle.
Stowed + R -> NormalDraw -> relaxed drawn.
Drawn + MMB -> EnterCombat -> CombatIdle. Unlock -> ExitCombat when no action pending. Lock-on while stowed never draws weapon.
Drawn + attack -> direct attack; RMB -> defensive action without mandatory guard entry. Dodge independent of weapon state. Sprint permits escape after action cancel window; may override lock-on (proposed). R stows when permitted. Automatic stowing after inactivity is proposed; exact timeout and conditions unresolved; enemy aggression alone must not prevent disengagement. Attack during stowing should interrupt when safe.
QuickDraw proposed 0.20–0.30s; NormalDraw/StowWeapon 0.60–0.80s; existing EnterCombat/ExitCombat 0.60s. New timings provisional.
QuickDraw must match LightAttack01 opening pose AND momentum: shoulder, elbow, forearm, wrist, sword grip/orientation, pelvis, torso, feet and weight transfer. Reach, grip, draw, windup; transfer attachment precisely at grip contact without visible teleportation. Preserve approved clips. Heavy draw may require QuickDrawHeavy if opening pose differs. Defensive draw also requires responsive compatible handling, not an extra mandatory guard delay.

## 5. Tap/hold interpretation
Proposed initial heavy threshold 200ms (test 100–350ms). Release before threshold -> light; reach threshold -> heavy. Begin compatible preparation on button-down where possible; do not execute light damage before classification or wait full threshold for every tap. Resolve branch, release/charge behavior and network validation in testing. No unlimited queued inputs.

## 6. Targeting and locomotion
Free mode: free camera, movement/attack-directed facing. Locked mode: camera tracks selected enemy, target-oriented facing, strafing, directional dodge relative to target, targeting assistance. Lock-on optional; does not authorize attacks or force drawing. Release invalid/dead/out-of-range target; brief obstruction need not immediately break lock. Sprint escape should be possible. Preserve existing approved unarmed locomotion; add relaxed drawn carry and combat locomotion. Crouch/jump remain available outside incompatible committed actions.

## 7. Weapon identity
| Type | Speed | Commitment | Reach | Impact |
|---|---|---|---|---|
| Dagger | Very fast | Low | Very short | Light |
| Shortsword | Fast | Low–medium | Short | Moderate |
| Longsword | Moderate | Medium | Medium | Strong |
| Greatsword | Slow | Very high | Long | Massive |
| Axe | Moderate | High | Medium | Heavy |
| Warhammer | Slow | High | Medium | Massive |
| Spear | Moderate | Medium | Very long | Focused |
Different weapon data and animations, not merely damage changes.

## 8. Attack phases
Windup: restricted movement, moderate rotation, attack-dependent cancellation. Active: attack-driven displacement, highly restricted rotation, generally no cancellation. Follow-through: limited control, preserve momentum. Early recovery: gradually restore control, configured cancellation. Late recovery: restore movement and allow next actions. No unrestricted strafing/sprinting mid-strike; no unnecessary lock after recovery.
Use collision-aware code-controlled displacement, provisional shortsword Light01 0.35m, Light02 0.25m, Light03 0.45m, Heavy01 0.60m. Never push through walls or characters.

## 9. Combo timing
Existing shortsword clips, clip-relative zero-based frames at 30 FPS, recommended timings pending gameplay verification:
| Clip | Duration | Windup | Active | Impact | Follow-through | Buffer | Combo transition |
|---|---|---|---|---|---|---|---|
| LightAttack01 | .633s | 0–9 | 10–14 | 13 | 15–19 | 8–18 | 18–19 |
| LightAttack02 | .500s | 0–5 | 6–10 | 8 | 11–15 | 5–14 | 14–15 |
| LightAttack03 | 1.300s | 0–9 | 10–15 | 12 | 16–21 | Final | None |
| HeavyAttack01 | 2.400s | 0–34 | 35–40 | 38 | 41–49 | Standalone initially | None |
Recovery01/02 .700s each; recommended cancellation frames 8–21. Light03 recovery 22–39, cancel 26–39. Heavy recovery 50–72, cancel 55–72. Validate endpoint indexing against actual imported clips.
Light01 -> Light02 -> Light03 when buffered; otherwise Light01 -> Recovery01 -> CombatIdle, Light02 -> Recovery02 -> CombatIdle; final light/heavy recover to CombatIdle. Preserve grip, wrist orientation, foot placement and continuity. Limited buffer; no infinite attack queue.

## 10. Hitstop and feedback
On valid contact, localized brief animation freeze/slowdown of attacker and target, then resume momentum. No hitstop on misses. Never globally freeze multiplayer via Time.timeScale.
Proposed normal hitstop: dagger 25ms, shortsword 50ms, longsword 70ms, greatsword 110ms, warhammer 130ms. Illustrative glancing multiplier .45, critical 1.3. Tune by contact and weapon.
Miss: swing audio only. Flesh: impact audio/reaction. Armor: metallic feedback/sparks where appropriate. Shield: block reaction. Parry: distinct sharp clash. Heavy critical: stronger reaction and camera impulse. Feedback reflects physical contact, not just damage.

## 11. Blocking and parrying
RMB press starts defensive action; eligible contact within proposed 150ms perfect-parry window deflects; continued hold becomes normal block. Perfect parry negates eligible damage, low stamina cost, enemy posture pressure. Normal block equipment-dependent damage mitigation, stamina consumption and defender posture pressure. Failed defense receives damage. Guard break creates vulnerability. Parry spam must not grant permanent protection. Clearly communicate attacks requiring other defensive responses.
Example: timed parry of overhead strike, repeat on follow-up, break enemy posture, exploit counterattack opening. Passive block incurs greater defensive pressure.

## 12. Health, stamina, posture
Health = survival; stamina = action capacity; posture pressure = defensive stability (higher pressure closer to break). Walking no stamina cost; sprint continuous; light low; heavy high; dodge moderate; block impact-dependent; perfect parry low. Light/heavy damage enemy posture, heavy more; normal block builds defender pressure; parry builds attacker pressure. Exact formulas, regeneration, modifiers and guard-break rules TBD. Avoid mindless spam without artificial restriction.

## 13. Dodge
Independent of weapon drawn/stowed/ready and lock-on. Directional movement, stamina cost, limited invulnerability, recovery and attack cancellation constraints. Proposed illustrative 550ms total: startup 0–100ms, invulnerability 100–300ms, recovery 300–550ms. Tune in gameplay. Hurtboxes follow animation; eligible damage rejected during invulnerability; environmental collision remains active. No teleporting through walls. Free mode input-relative; locked mode target-relative. Binding TBD.

## 14. Anatomical collision
Existing 17 bone-attached hurtboxes: head, neck, chest, abdomen, pelvis, paired upper arms, forearms, hands, thighs, calves, feet. CharacterController capsule remains environmental collision only. Sweep/sample weapon trajectory continuously during active windows to reduce tunneling. Track hit targets per swing; overlapping multiple hurtboxes must not multiply damage; distinct enemies may be hit if physically reached. Armor regions correspond to anatomy; damage multipliers and injuries TBD.

## 15. Reactions
Light flinch, heavy stagger, guard recoil, parry recoil, guard break, knockdown, death. Not every hit interrupts every action; weapon/attack-specific interruption and stability, armor and vulnerability matter. Do not rely solely on damage.

## 16. Gameplay examples
1. Avoidance: bandits detect player with stowed sword; sprint past, dodge incoming attack without drawing, escape. No forced posture.
2. Ambush: dodge, tap LMB QuickDraw -> Light01, buffer Light02/03, parry after recovery, hold LMB heavy counter, recover, R stow. No lock-on or mandatory EnterCombat.
3. Deliberate duel: R NormalDraw, MMB EnterCombat, circle with WASD, timed RMB parry, heavy counter, dodge, unlock ExitCombat, R StowWeapon.
4. Greatsword: equip automatically replaces hip holder with back harness; heavy draw/attack, limited windup adjustment, committed strike, strong hitstop/posture damage, wait for recovery cancel before dodging second enemy.
5. Escape mid-fight: finish Light01, request sprint, execute at allowed cancellation window, run with drawn sword, optionally release lock automatically, stow when safe. Enemy aggression does not trap player in combat.
6. Dungeon: draw casually with R after suspicious sound, enemy presence does not change posture; voluntarily lock on to raise guard or attack/block directly; unlock to lower guard, stow when desired.

## 17. Architecture
Separate weapon equipment, handling (stowed/drawing/drawn/stowing), targeting (free/locked), posture (relaxed/entering/ready/exiting), combat action (attack/block/parry/dodge/recovery), condition (normal/stagger/knockdown/incapacitated/dead). Animator reflects gameplay, not sole authority. Existing InCombat bool is insufficient as entire gameplay state. Data-driven weapon configurations.
Multiplayer: owning client input and immediate presentation with reconciliation; server authoritative equipment, attack validity, damage, health/posture, death; server-validated stamina; synchronized holder/weapon attachments; localized hitstop. Validate timing, equipment, character state, eligibility and collision; clients cannot arbitrarily declare damage. Prediction/lag compensation strategy TBD. Test remote clients, simultaneous attacks, synchronization and abuse cases.

## 18. Animation library
Existing nine shortsword clips: Shortsword_CombatIdle, EnterCombat, ExitCombat, LightAttack01, LightAttack02, LightAttack03, HeavyAttack01, Recovery01, Recovery02 (all use Shortsword_ prefix).
Required proposed eighteen: Shortsword_QuickDraw, NormalDraw, StowWeapon, RelaxedIdle, RelaxedWalk, RelaxedJog, RelaxedSprint, CombatWalkForward, CombatWalkBackward, CombatStrafeLeft, CombatStrafeRight, BlockEnter, BlockIdle, BlockExit, Parry, BlockReaction, ParryReaction, GuardBreak (all Shortsword_ prefix).
Conditional: Shortsword_QuickDrawHeavy. Shared dodge/stagger/knockdown/death clips additional. Some locomotion may be shared or layered. Defensive draw path must be evaluated.
Preserve approved animations, wrist/forearm orientation, weight transfer, grip, foot placement, skeletal alignment, smooth blending, minimal clipping. Author new clips against approved endpoints; avoid unrelated revisions.

## 19. Roadmap
1. Character foundation — existing approved locomotion, crouch, landing, skeletal alignment, collision.
2. Combat foundation — existing 17 hurtboxes, health, diagnostics, dummy.
3. Shortsword animation foundation — nine existing clips and Animator setup in progress.
4. Weapon equipment — next recommended task: holders, definitions, attachment points, synchronization.
5. Drawing/stowing animations and attachment switching.
6. Combat controller: tap/hold, buffering, states, commitment/cancellation.
7. Physical attacks: swept collision, validation, reactions, hitstop.
8. Defense: stamina, dodge, invulnerability, block/parry/posture.
9. Combat movement: relaxed carry, lock-on, strafe, disengage.
10. Multiplayer testing and balancing.
11. Weapon expansion and enemy integration.

## 20. Decisions and open issues
Established: no manual combat mode, no enemy-triggered stance/draw, automatic holders without scabbards or independent items, tap/hold LMB, QuickDraw, NormalDraw, voluntary lock-on EnterCombat. Proposed: R and MMB bindings, hitstop and dodge timings, displacement, holder locations, sprint lock override, automatic stowing. Unresolved: dodge binding, stowing timeout/conditions, heavy charge levels, heavy/defensive draw compatibility, stamina/posture formulas, armor multipliers, critical behavior, network prediction.
Current limitations: Animator assumes sword already in hand; equipment lifecycle and new draw/carry clips not implemented; multiplayer combat unverified. Existing animation/diagnostic foundations do not imply complete gameplay implementation.
