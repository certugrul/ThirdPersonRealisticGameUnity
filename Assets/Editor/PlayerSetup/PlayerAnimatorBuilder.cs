using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace LostTemple.Editor.PlayerSetup
{
    public static class PlayerAnimatorBuilder
    {
        public const string ControllerPath = "Assets/Characters/Player/Animations/PlayerAnimator.controller";

        [MenuItem("LostTemple/Stage 1/2. Build Player Animator Controller")]
        public static AnimatorController BuildAnimator()
        {
            var clips = LoadClips(CharacterImportConfigurator.AnimationsFolder);
            Debug.Log($"[PlayerAnimatorBuilder] Found {clips.Count} animation clips.");

            if (AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath) != null)
                AssetDatabase.DeleteAsset(ControllerPath);

            var controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);

            // Parameters
            controller.AddParameter("MoveX", AnimatorControllerParameterType.Float);
            controller.AddParameter("MoveY", AnimatorControllerParameterType.Float);
            controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            controller.AddParameter("GaitSpeed", AnimatorControllerParameterType.Float);
            controller.AddParameter("TurnAngle", AnimatorControllerParameterType.Float);
            controller.AddParameter("VerticalVelocity", AnimatorControllerParameterType.Float);
            controller.AddParameter("JumpSpeed", AnimatorControllerParameterType.Float);
            controller.AddParameter("JumpVariant", AnimatorControllerParameterType.Int);
            controller.AddParameter("AirTime", AnimatorControllerParameterType.Float);
            controller.AddParameter("FallHeight", AnimatorControllerParameterType.Float);
            controller.AddParameter("IdleVariant", AnimatorControllerParameterType.Float);
            controller.AddParameter("IsGrounded", AnimatorControllerParameterType.Bool);
            controller.AddParameter("IsCrouching", AnimatorControllerParameterType.Bool);
            controller.AddParameter("IsMoving", AnimatorControllerParameterType.Bool);
            controller.AddParameter("HasInput", AnimatorControllerParameterType.Bool);
            controller.AddParameter("IsSprinting", AnimatorControllerParameterType.Bool);
            controller.AddParameter("Jump", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("HardStop", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("WalkStop", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("TurnLeft", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("TurnRight", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("Turn180", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("IsTraversing", AnimatorControllerParameterType.Bool);
            controller.AddParameter("Vault", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("Climb", AnimatorControllerParameterType.Trigger);

            var layers = controller.layers;
            layers[0].iKPass = true;
            controller.layers = layers;

            var root = controller.layers[0].stateMachine;

            // --- Idle Blend Tree (Idle + Natural Variation) ---
            var idleState = root.AddState("IdleState", new Vector3(260, 40, 0));
            var idleTree = new BlendTree
            {
                name = "IdleBlendTree",
                blendType = BlendTreeType.Simple1D,
                blendParameter = "IdleVariant",
                useAutomaticThresholds = false
            };
            AssetDatabase.AddObjectToAsset(idleTree, controller);
            AddMotion(idleTree, clips, "Idle", 0f);
            AddMotion(idleTree, clips, "Idle_Variation", 1f);
            idleState.motion = idleTree;
            root.defaultState = idleState;

            // --- Start Moving ---
            var startMovingState = root.AddState("StartMoving", new Vector3(520, -40, 0));
            startMovingState.motion = GetClip(clips, "Start_Moving");

            // --- 2D Freeform Directional Locomotion Blend Tree ---
            var locoState = root.AddState("Locomotion", new Vector3(520, 80, 0));
            var locoTree = new BlendTree
            {
                name = "Locomotion2D",
                blendType = BlendTreeType.FreeformDirectional2D,
                blendParameter = "MoveX",
                blendParameterY = "MoveY"
            };
            AssetDatabase.AddObjectToAsset(locoTree, controller);
            AddMotion2D(locoTree, clips, "Idle", new Vector2(0f, 0f));
            AddMotion2D(locoTree, clips, "Walk_Forward", new Vector2(0f, 1.6f));
            AddMotion2D(locoTree, clips, "Walk_Backward", new Vector2(0f, -1.6f));
            AddMotion2D(locoTree, clips, "Walk_Left", new Vector2(-1.5f, 0f));
            AddMotion2D(locoTree, clips, "Walk_Right", new Vector2(1.5f, 0f));
            AddMotion2D(locoTree, clips, "Jog", new Vector2(0f, 3.2f));
            AddMotion2D(locoTree, clips, "Run", new Vector2(0f, 4.5f));
            AddMotion2D(locoTree, clips, "Sprint", new Vector2(0f, 6.6f));
            locoState.motion = locoTree;

            // --- Stop / Hard Brake (Run To Stop with momentum recovery) ---
            var stopState = root.AddState("Stop", new Vector3(520, 180, 0));
            stopState.motion = GetClip(clips, "Stop");

            var runStopState = root.AddState("RunStop", new Vector3(520, 260, 0));
            runStopState.motion = GetClip(clips, "Run_Stop") ?? GetClip(clips, "Stop");

            // --- Crouch 1D Blend Tree ---
            var crouchState = root.AddState("CrouchLocomotion", new Vector3(260, 220, 0));
            var crouchTree = new BlendTree
            {
                name = "CrouchBlendTree",
                blendType = BlendTreeType.Simple1D,
                blendParameter = "Speed",
                useAutomaticThresholds = false
            };
            AssetDatabase.AddObjectToAsset(crouchTree, controller);
            AddMotion(crouchTree, clips, "Crouch_Idle", 0f);
            AddMotion(crouchTree, clips, "Crouch_Walk", 1.2f);
            crouchState.motion = crouchTree;
            crouchState.speed = 0.88f;

            // --- 7 Crisp Dedicated Jump States (Zero muddy blending between walk/stand/run jumps!) ---
            // Running jump variants 0..2 share the verified Jump_Run clip (JumpRun_1 mirrors lead leg/arm
            // and PlayerBiomechanicsController layers subtle arm-posture variations on JumpRun_1 & JumpRun_2);
            // JumpRun_3 uses the dedicated Jump_Run_4 clip.
            // Walking jump uses JumpWalk_0 / JumpWalk_1 (mirrored) to launch naturally from the leading foot.
            var standClip = GetClip(clips, "Jump_Stand") ?? GetClip(clips, "Jump_Start");
            var walkJumpClip = GetClip(clips, "Jump_Walk") ?? standClip;
            var runJump0 = GetClip(clips, "Jump_Run") ?? GetClip(clips, "Jump_Start");
            var runJump3 = GetClip(clips, "Jump_Run_4") ?? runJump0;

            var jumpStandState = root.AddState("JumpStand", new Vector3(800, -180, 0));
            jumpStandState.motion = standClip;
            jumpStandState.speed = 0.92f;

            var jumpWalk0State = root.AddState("JumpWalk_0", new Vector3(800, -110, 0));
            jumpWalk0State.motion = walkJumpClip;
            jumpWalk0State.mirror = false;
            jumpWalk0State.speed = 0.95f;

            var jumpWalk1State = root.AddState("JumpWalk_1", new Vector3(800, -40, 0));
            jumpWalk1State.motion = walkJumpClip;
            jumpWalk1State.mirror = true;
            jumpWalk1State.speed = 0.95f;

            var jumpRun0State = root.AddState("JumpRun_0", new Vector3(1040, -180, 0));
            jumpRun0State.motion = runJump0;
            jumpRun0State.mirror = false;
            jumpRun0State.speed = 0.90f;

            var jumpRun1State = root.AddState("JumpRun_1", new Vector3(1040, -110, 0));
            jumpRun1State.motion = runJump0;
            jumpRun1State.mirror = true;
            jumpRun1State.speed = 0.90f;

            var jumpRun2State = root.AddState("JumpRun_2", new Vector3(1040, -40, 0));
            jumpRun2State.motion = runJump0;
            jumpRun2State.mirror = false;
            jumpRun2State.speed = 0.90f;

            var jumpRun3State = root.AddState("JumpRun_3", new Vector3(1040, 30, 0));
            jumpRun3State.motion = runJump3;
            jumpRun3State.mirror = false;
            jumpRun3State.speed = 0.90f;

            var jumpLoopState = root.AddState("JumpLoop", new Vector3(800, 40, 0));
            jumpLoopState.motion = GetClip(clips, "Fall_Loop") ?? GetClip(clips, "Jump_Loop");

            var jumpLandState = root.AddState("JumpLand", new Vector3(720, 160, 0));
            jumpLandState.motion = GetClip(clips, "Jump_Land");

            var runLandState = root.AddState("RunLand", new Vector3(940, 160, 0));
            runLandState.motion = GetClip(clips, "Run_Land") ?? GetClip(clips, "Jump_Land");

            // --- Turns ---
            var turnLeftState = root.AddState("TurnLeft", new Vector3(40, -60, 0));
            turnLeftState.motion = GetClip(clips, "Turn_Left");
            turnLeftState.speed = 0.90f;

            var turnRightState = root.AddState("TurnRight", new Vector3(40, 40, 0));
            turnRightState.motion = GetClip(clips, "Turn_Right");
            turnRightState.speed = 0.90f;

            var turn180State = root.AddState("Turn180", new Vector3(40, 140, 0));
            turn180State.motion = GetClip(clips, "Turn_180");
            turn180State.speed = 0.90f;

            // --- Traversal (Vault Over & Climb / Mantle Up) ---
            var vaultState = root.AddState("VaultOver", new Vector3(1040, 140, 0));
            vaultState.motion = GetClip(clips, "Vault_Over");
            vaultState.speed = 0.98f;

            var climbState = root.AddState("ClimbUp", new Vector3(1040, 220, 0));
            climbState.motion = GetClip(clips, "Climb_Up");
            climbState.speed = 1.12f;

            // --- Transitions ---
            // Direct responsive Idle <-> Locomotion (no 2.93s StartMoving delay blocking Walk!)
            var idleToLoco = MakeTransition(idleState, locoState, 0.22f, false);
            idleToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsMoving");
            idleToLoco.AddCondition(AnimatorConditionMode.IfNot, 0, "IsCrouching");

            // Keep StartMoving available for state completeness with quick exit into Locomotion
            var startToLoco = MakeTransition(startMovingState, locoState, 0.14f, true, 0.25f);
            startToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsMoving");
            var startToIdle = MakeTransition(startMovingState, idleState, 0.14f, false);
            startToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "IsMoving");

            // Locomotion -> RunStop (athletic momentum brake on HardStop trigger from run/sprint) or calm Idle
            var locoToRunStop = MakeTransition(locoState, runStopState, 0.08f, false);
            locoToRunStop.AddCondition(AnimatorConditionMode.If, 0, "HardStop");

            // ONLY cancel RunStop if the player actively presses WASD again (HasInput), NEVER during deceleration!
            var runStopToIdle = MakeTransition(runStopState, idleState, 0.24f, true, 0.72f);
            runStopToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "HasInput");

            var runStopToLoco = MakeTransition(runStopState, locoState, 0.12f, false);
            runStopToLoco.AddCondition(AnimatorConditionMode.If, 0, "HasInput");

            // Subtle WalkStop (Stop Walking) when releasing WASD at walking speed
            var locoToWalkStop = MakeTransition(locoState, stopState, 0.12f, false);
            locoToWalkStop.AddCondition(AnimatorConditionMode.If, 0, "WalkStop");

            var locoToIdle = MakeTransition(locoState, idleState, 0.32f, false);
            locoToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "IsMoving");
            locoToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "HasInput");

            var stopToIdle = MakeTransition(stopState, idleState, 0.22f, true, 0.35f);
            stopToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "HasInput");

            var stopToLoco = MakeTransition(stopState, locoState, 0.10f, false);
            stopToLoco.AddCondition(AnimatorConditionMode.If, 0, "HasInput");

            // Crouch transitions (smooth, weighty drop and rise synced with capsule & camera)
            var idleToCrouch = MakeTransition(idleState, crouchState, 0.38f, false);
            idleToCrouch.AddCondition(AnimatorConditionMode.If, 0, "IsCrouching");

            var locoToCrouch = MakeTransition(locoState, crouchState, 0.34f, false);
            locoToCrouch.AddCondition(AnimatorConditionMode.If, 0, "IsCrouching");

            var crouchToIdle = MakeTransition(crouchState, idleState, 0.36f, false);
            crouchToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "IsCrouching");
            crouchToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "IsMoving");

            var crouchToLoco = MakeTransition(crouchState, locoState, 0.30f, false);
            crouchToLoco.AddCondition(AnimatorConditionMode.IfNot, 0, "IsCrouching");
            crouchToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsMoving");

            // Dedicated Jump Entry Transitions (Stand / Walk / 4 Running Jump Variants)
            var toStand = root.AddAnyStateTransition(jumpStandState);
            toStand.hasExitTime = false; toStand.duration = 0.12f; toStand.canTransitionToSelf = false;
            toStand.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toStand.AddCondition(AnimatorConditionMode.Less, 0.6f, "JumpSpeed");

            var toWalk0 = root.AddAnyStateTransition(jumpWalk0State);
            toWalk0.hasExitTime = false; toWalk0.duration = 0.15f; toWalk0.canTransitionToSelf = false;
            toWalk0.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toWalk0.AddCondition(AnimatorConditionMode.Greater, 0.6f, "JumpSpeed");
            toWalk0.AddCondition(AnimatorConditionMode.Less, 3.5f, "JumpSpeed");
            toWalk0.AddCondition(AnimatorConditionMode.Equals, 0, "JumpVariant");

            var toWalk1 = root.AddAnyStateTransition(jumpWalk1State);
            toWalk1.hasExitTime = false; toWalk1.duration = 0.15f; toWalk1.canTransitionToSelf = false;
            toWalk1.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toWalk1.AddCondition(AnimatorConditionMode.Greater, 0.6f, "JumpSpeed");
            toWalk1.AddCondition(AnimatorConditionMode.Less, 3.5f, "JumpSpeed");
            toWalk1.AddCondition(AnimatorConditionMode.Equals, 1, "JumpVariant");

            var toRun0 = root.AddAnyStateTransition(jumpRun0State);
            toRun0.hasExitTime = false; toRun0.duration = 0.10f; toRun0.canTransitionToSelf = false;
            toRun0.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toRun0.AddCondition(AnimatorConditionMode.Greater, 3.5f, "JumpSpeed");
            toRun0.AddCondition(AnimatorConditionMode.Equals, 0, "JumpVariant");

            var toRun1 = root.AddAnyStateTransition(jumpRun1State);
            toRun1.hasExitTime = false; toRun1.duration = 0.10f; toRun1.canTransitionToSelf = false;
            toRun1.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toRun1.AddCondition(AnimatorConditionMode.Greater, 3.5f, "JumpSpeed");
            toRun1.AddCondition(AnimatorConditionMode.Equals, 1, "JumpVariant");

            var toRun2 = root.AddAnyStateTransition(jumpRun2State);
            toRun2.hasExitTime = false; toRun2.duration = 0.10f; toRun2.canTransitionToSelf = false;
            toRun2.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toRun2.AddCondition(AnimatorConditionMode.Greater, 3.5f, "JumpSpeed");
            toRun2.AddCondition(AnimatorConditionMode.Equals, 2, "JumpVariant");

            var toRun3 = root.AddAnyStateTransition(jumpRun3State);
            toRun3.hasExitTime = false; toRun3.duration = 0.10f; toRun3.canTransitionToSelf = false;
            toRun3.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toRun3.AddCondition(AnimatorConditionMode.Greater, 3.5f, "JumpSpeed");
            toRun3.AddCondition(AnimatorConditionMode.Equals, 3, "JumpVariant");

            // Shared clean exits for standing & running jump states (ZERO flat-ground falling!)
            foreach (var js in new[] { jumpStandState, jumpRun0State, jumpRun1State, jumpRun2State, jumpRun3State })
            {
                var jToFall = MakeTransition(js, jumpLoopState, 0.16f, false);
                jToFall.AddCondition(AnimatorConditionMode.IfNot, 0, "IsGrounded");
                jToFall.AddCondition(AnimatorConditionMode.Greater, 2.2f, "FallHeight");

                var jToIdle = MakeTransition(js, idleState, 0.22f, false);
                jToIdle.AddCondition(AnimatorConditionMode.If, 0, "IsGrounded");
                jToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "HasInput");
                jToIdle.AddCondition(AnimatorConditionMode.Less, 0.1f, "VerticalVelocity");

                var jToLoco = MakeTransition(js, locoState, 0.22f, false);
                jToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsGrounded");
                jToLoco.AddCondition(AnimatorConditionMode.If, 0, "HasInput");
                jToLoco.AddCondition(AnimatorConditionMode.Less, 0.1f, "VerticalVelocity");
            }

            // Softer landing exit blends for walking jumps (0.24s)
            foreach (var js in new[] { jumpWalk0State, jumpWalk1State })
            {
                var jToFall = MakeTransition(js, jumpLoopState, 0.16f, false);
                jToFall.AddCondition(AnimatorConditionMode.IfNot, 0, "IsGrounded");
                jToFall.AddCondition(AnimatorConditionMode.Greater, 2.2f, "FallHeight");

                var jToIdle = MakeTransition(js, idleState, 0.24f, false);
                jToIdle.AddCondition(AnimatorConditionMode.If, 0, "IsGrounded");
                jToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "HasInput");
                jToIdle.AddCondition(AnimatorConditionMode.Less, 0.1f, "VerticalVelocity");

                var jToLoco = MakeTransition(js, locoState, 0.24f, false);
                jToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsGrounded");
                jToLoco.AddCondition(AnimatorConditionMode.If, 0, "HasInput");
                jToLoco.AddCondition(AnimatorConditionMode.Less, 0.1f, "VerticalVelocity");
            }

            var locoToFall = MakeTransition(locoState, jumpLoopState, 0.16f, false);
            locoToFall.AddCondition(AnimatorConditionMode.IfNot, 0, "IsGrounded");
            locoToFall.AddCondition(AnimatorConditionMode.Greater, 2.2f, "FallHeight");

            var idleToFall = MakeTransition(idleState, jumpLoopState, 0.16f, false);
            idleToFall.AddCondition(AnimatorConditionMode.IfNot, 0, "IsGrounded");
            idleToFall.AddCondition(AnimatorConditionMode.Greater, 2.2f, "FallHeight");

            // RunLand & JumpLand are EXCLUSIVELY for recovering from genuine high falls (Fall_Loop)
            var loopToRunLand = MakeTransition(jumpLoopState, runLandState, 0.12f, false);
            loopToRunLand.AddCondition(AnimatorConditionMode.If, 0, "IsGrounded");
            loopToRunLand.AddCondition(AnimatorConditionMode.Greater, 3.5f, "Speed");

            var loopToLand = MakeTransition(jumpLoopState, jumpLandState, 0.12f, false);
            loopToLand.AddCondition(AnimatorConditionMode.If, 0, "IsGrounded");
            loopToLand.AddCondition(AnimatorConditionMode.Less, 3.5f, "Speed");

            var runLandToLoco = MakeTransition(runLandState, locoState, 0.20f, true, 0.45f);
            runLandToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsMoving");

            var runLandToIdle = MakeTransition(runLandState, idleState, 0.20f, true, 0.60f);
            runLandToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "IsMoving");

            var landToLoco = MakeTransition(jumpLandState, locoState, 0.20f, false);
            landToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsMoving");

            MakeTransition(jumpLandState, idleState, 0.20f, true, 0.55f);

            // Turn in place transitions from Idle
            AddTurnTransitions(idleState, locoState, turnLeftState, "TurnLeft");
            AddTurnTransitions(idleState, locoState, turnRightState, "TurnRight");
            AddTurnTransitions(idleState, locoState, turn180State, "Turn180");

            // Traversal transitions (Vault Over & Climb Up)
            var toVault = root.AddAnyStateTransition(vaultState);
            toVault.hasExitTime = false; toVault.duration = 0.10f; toVault.canTransitionToSelf = false;
            toVault.AddCondition(AnimatorConditionMode.If, 0, "Vault");

            var toClimb = root.AddAnyStateTransition(climbState);
            toClimb.hasExitTime = false; toClimb.duration = 0.12f; toClimb.canTransitionToSelf = false;
            toClimb.AddCondition(AnimatorConditionMode.If, 0, "Climb");

            var vaultToLoco = MakeTransition(vaultState, locoState, 0.20f, false);
            vaultToLoco.AddCondition(AnimatorConditionMode.IfNot, 0, "IsTraversing");
            vaultToLoco.AddCondition(AnimatorConditionMode.If, 0, "HasInput");

            var vaultToIdle = MakeTransition(vaultState, idleState, 0.24f, false);
            vaultToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "IsTraversing");
            vaultToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "HasInput");

            var climbToLoco = MakeTransition(climbState, locoState, 0.22f, false);
            climbToLoco.AddCondition(AnimatorConditionMode.IfNot, 0, "IsTraversing");
            climbToLoco.AddCondition(AnimatorConditionMode.If, 0, "HasInput");

            var climbToIdle = MakeTransition(climbState, idleState, 0.26f, false);
            climbToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "IsTraversing");
            climbToIdle.AddCondition(AnimatorConditionMode.IfNot, 0, "HasInput");

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            // Always re-link the new controller GUID onto Player.prefab and any open scene Player instance
            const string prefabPath = "Assets/Characters/Player/Prefabs/Player.prefab";
            if (AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) != null)
            {
                var prefabRoot = PrefabUtility.LoadPrefabContents(prefabPath);
                try
                {
                    var anim = prefabRoot.GetComponentInChildren<Animator>(true);
                    if (anim != null)
                    {
                        anim.runtimeAnimatorController = controller;
                        EditorUtility.SetDirty(anim);
                        PrefabUtility.SaveAsPrefabAsset(prefabRoot, prefabPath);
                    }
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(prefabRoot);
                }
            }

            var scenePlayer = GameObject.Find("Player");
            if (scenePlayer != null)
            {
                var anim = scenePlayer.GetComponentInChildren<Animator>(true);
                if (anim != null)
                {
                    anim.runtimeAnimatorController = controller;
                    EditorUtility.SetDirty(anim);
                    UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scenePlayer.scene);
                }
            }

            Debug.Log($"[PlayerAnimatorBuilder] Created & linked AnimatorController at {ControllerPath}");
            return controller;
        }

        private static void AddTurnTransitions(AnimatorState idleState, AnimatorState locoState, AnimatorState turnState, string trigger)
        {
            var toTurn = MakeTransition(idleState, turnState, 0.18f, false);
            toTurn.AddCondition(AnimatorConditionMode.If, 0, trigger);
            toTurn.AddCondition(AnimatorConditionMode.IfNot, 0, "IsMoving");
            toTurn.AddCondition(AnimatorConditionMode.IfNot, 0, "IsCrouching");

            MakeTransition(turnState, idleState, 0.24f, true, 0.85f);

            var cancelToLoco = MakeTransition(turnState, locoState, 0.18f, false);
            if (cancelToLoco != null) cancelToLoco.AddCondition(AnimatorConditionMode.If, 0, "IsMoving");
        }

        private static AnimatorStateTransition MakeTransition(
            AnimatorState from,
            AnimatorState to,
            float duration,
            bool hasExitTime,
            float exitTime = 0.9f)
        {
            if (from == null || to == null) return null;
            var t = from.AddTransition(to);
            t.duration = duration;
            t.hasExitTime = hasExitTime;
            t.exitTime = exitTime;
            t.hasFixedDuration = true;
            return t;
        }

        private static Dictionary<string, AnimationClip> LoadClips(string folder)
        {
            var dict = new Dictionary<string, AnimationClip>();
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { folder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var clip = AssetDatabase.LoadAllAssetsAtPath(path)
                    .OfType<AnimationClip>()
                    .FirstOrDefault(c => !c.name.StartsWith("__preview__"));
                if (clip != null)
                {
                    string key = System.IO.Path.GetFileNameWithoutExtension(path);
                    dict[key] = clip;
                }
            }
            return dict;
        }

        private static AnimationClip GetClip(Dictionary<string, AnimationClip> clips, string key)
        {
            if (clips.TryGetValue(key, out var clip)) return clip;
            Debug.LogWarning($"[PlayerAnimatorBuilder] Missing animation clip '{key}'.");
            return null;
        }

        private static void AddMotion(BlendTree tree, Dictionary<string, AnimationClip> clips, string key, float threshold)
        {
            var clip = GetClip(clips, key);
            if (clip != null) tree.AddChild(clip, threshold);
        }

        private static void AddMotion2D(BlendTree tree, Dictionary<string, AnimationClip> clips, string key, Vector2 pos)
        {
            var clip = GetClip(clips, key);
            if (clip != null) tree.AddChild(clip, pos);
        }
    }
}
