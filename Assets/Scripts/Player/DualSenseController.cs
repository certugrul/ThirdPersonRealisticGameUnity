using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.DualShock;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace LostTemple.Player
{
    public enum TriggerEffectMode : byte
    {
        Off = 0x00,
        ContinuousResistance = 0x01,
        SectionResistance = 0x02,
        Vibration = 0x06
    }

    [Serializable]
    public struct AdaptiveTriggerConfig : IEquatable<AdaptiveTriggerConfig>
    {
        public TriggerEffectMode Mode;
        public byte StartPosition;
        public byte EndPosition;
        public byte Force;
        public byte Frequency;

        public static AdaptiveTriggerConfig Off => new AdaptiveTriggerConfig
        {
            Mode = TriggerEffectMode.Off,
            StartPosition = 0,
            EndPosition = 0,
            Force = 0,
            Frequency = 0
        };

        public static AdaptiveTriggerConfig Continuous(byte startPosition, byte force) => new AdaptiveTriggerConfig
        {
            Mode = TriggerEffectMode.ContinuousResistance,
            StartPosition = startPosition,
            EndPosition = 0,
            Force = force,
            Frequency = 0
        };

        public static AdaptiveTriggerConfig Section(byte startPosition, byte endPosition, byte force) => new AdaptiveTriggerConfig
        {
            Mode = TriggerEffectMode.SectionResistance,
            StartPosition = startPosition,
            EndPosition = endPosition,
            Force = force,
            Frequency = 0
        };

        public static AdaptiveTriggerConfig Vibration(byte startPosition, byte amplitude, byte frequency) => new AdaptiveTriggerConfig
        {
            Mode = TriggerEffectMode.Vibration,
            StartPosition = startPosition,
            EndPosition = 0,
            Force = amplitude,
            Frequency = frequency
        };

        public void WriteTo(byte[] buffer, int offset)
        {
            for (int i = 0; i < 11; i++)
                buffer[offset + i] = 0;

            buffer[offset] = (byte)Mode;
            switch (Mode)
            {
                case TriggerEffectMode.ContinuousResistance:
                    buffer[offset + 1] = StartPosition;
                    buffer[offset + 2] = Force;
                    break;
                case TriggerEffectMode.SectionResistance:
                    buffer[offset + 1] = StartPosition;
                    buffer[offset + 2] = EndPosition;
                    buffer[offset + 3] = Force;
                    break;
                case TriggerEffectMode.Vibration:
                    buffer[offset + 1] = StartPosition;
                    buffer[offset + 2] = Force;
                    buffer[offset + 3] = Frequency;
                    break;
            }
        }

        public bool Equals(AdaptiveTriggerConfig other)
        {
            return Mode == other.Mode
                   && StartPosition == other.StartPosition
                   && EndPosition == other.EndPosition
                   && Force == other.Force
                   && Frequency == other.Frequency;
        }

        public override bool Equals(object obj) => obj is AdaptiveTriggerConfig other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Mode;
                hash = (hash * 397) ^ StartPosition;
                hash = (hash * 397) ^ EndPosition;
                hash = (hash * 397) ^ Force;
                hash = (hash * 397) ^ Frequency;
                return hash;
            }
        }

        public static bool operator ==(AdaptiveTriggerConfig left, AdaptiveTriggerConfig right) => left.Equals(right);
        public static bool operator !=(AdaptiveTriggerConfig left, AdaptiveTriggerConfig right) => !left.Equals(right);
    }

    /// <summary>
    /// Dedicated PS5 DualSense / DualSense Edge hardware integration (safe managed C#, no unsafe code).
    /// Handles hot-plugging, combined USB (0x02) & Bluetooth (0x31 + IEEE CRC-32) HID output reports,
    /// dynamic Light Bar, Adaptive Triggers (L2/R2), and throttled haptic pulses with clean fallback
    /// to DualShock 4 and generic Gamepad rumble.
    /// </summary>
    [DisallowMultipleComponent]
    public class DualSenseController : MonoBehaviour
    {
        private struct RumblePulse
        {
            public float Low;
            public float High;
            public float Remaining;
            public float TotalDuration;
        }

        [Header("References")]
        [SerializeField] private ThirdPersonPlayerController playerController;
        [SerializeField] private PlayerFeelAudio feelAudio;
        [SerializeField] private PlayerTraversalController traversalController;

        [Header("Feedback Settings")]
        [SerializeField] private bool enableHaptics = true;
        [SerializeField] [Range(0f, 1f)] private float hapticIntensity = 0.85f;
        [SerializeField] private bool enableLightBar = true;
        [SerializeField] private bool enableAdaptiveTriggers = true;
        [SerializeField] [Range(0f, 1f)] private float triggerStrengthScale = 0.65f;
        [SerializeField] [Range(10f, 60f)] private float hidUpdateRateHz = 30f;

        [Header("Light Bar Colors")]
        [SerializeField] private Color idleWalkColor = new Color(0.12f, 0.52f, 0.45f);
        [SerializeField] private Color crouchColor = new Color(0.28f, 0.22f, 0.06f);
        [SerializeField] private Color sprintColor = new Color(0.85f, 0.42f, 0.10f);
        [SerializeField] private Color traversalColor = new Color(0.45f, 0.78f, 1.00f);
        [SerializeField] private Color impactFlashColor = new Color(1.00f, 0.85f, 0.55f);

        private const int MaxActivePulses = 8;
        private const int PayloadLength = 47;
        private const int UsbReportLength = 48;
        private const int BtReportLength = 78;

        private readonly RumblePulse[] _pulses = new RumblePulse[MaxActivePulses];
        private readonly byte[] _payloadBuffer = new byte[PayloadLength];
        private readonly byte[] _btCrcBuffer = new byte[74];
        private static readonly uint[] Crc32Table = BuildCrc32Table();

        private Gamepad _activeGamepad;
        private DualSenseGamepadHID _activeDualSense;
        private DualShockGamepad _activeDualShock;
        private bool _isDualSenseEdge;
        private bool _isBluetooth;
        private int _hidOutputReportSize = UsbReportLength;
        private byte _btSequenceId;
        private bool _isUsingGamepad;

        private float _currentLowMotor;
        private float _currentHighMotor;
        private Color _currentLightBarColor;
        private AdaptiveTriggerConfig _currentLeftTrigger = AdaptiveTriggerConfig.Off;
        private AdaptiveTriggerConfig _currentRightTrigger = AdaptiveTriggerConfig.Off;

        private float _lastSentLow = -1f;
        private float _lastSentHigh = -1f;
        private Color _lastSentColor = new Color(-1f, -1f, -1f);
        private AdaptiveTriggerConfig _lastSentLeftTrigger = AdaptiveTriggerConfig.Off;
        private AdaptiveTriggerConfig _lastSentRightTrigger = AdaptiveTriggerConfig.Off;
        private bool _hasSentInitialState;
        private float _sendCooldown;

        private float _impactFlash;
        private Color? _lightBarOverride;
        private AdaptiveTriggerConfig? _leftTriggerOverride;
        private AdaptiveTriggerConfig? _rightTriggerOverride;

        public Gamepad ActiveGamepad => _activeGamepad;
        public DualSenseGamepadHID ActiveDualSense => _activeDualSense;
        public DualShockGamepad ActiveDualShock => _activeDualShock;
        public bool IsGamepadConnected => _activeGamepad != null;
        public bool IsDualSenseConnected => _activeDualSense != null;
        public bool IsDualSenseEdge => _isDualSenseEdge;
        public bool IsBluetoothConnection => _isBluetooth;
        public bool IsUsingGamepad => _isUsingGamepad;

        public float CurrentLowMotor => _currentLowMotor;
        public float CurrentHighMotor => _currentHighMotor;
        public Color CurrentLightBarColor => _currentLightBarColor;
        public AdaptiveTriggerConfig CurrentLeftTrigger => _currentLeftTrigger;
        public AdaptiveTriggerConfig CurrentRightTrigger => _currentRightTrigger;

        public event Action<Gamepad> OnGamepadConnectionChanged;

        public void SetupReferences(
            ThirdPersonPlayerController controller,
            PlayerFeelAudio audioComp,
            PlayerTraversalController traversalComp)
        {
            playerController = controller;
            feelAudio = audioComp;
            traversalController = traversalComp;
        }

        private void Awake()
        {
            if (playerController == null)
                playerController = GetComponent<ThirdPersonPlayerController>();
            if (feelAudio == null)
                feelAudio = GetComponent<PlayerFeelAudio>();
            if (traversalController == null)
                traversalController = GetComponent<PlayerTraversalController>();

            _currentLightBarColor = idleWalkColor;
        }

        private void OnEnable()
        {
            InputSystem.onDeviceChange += HandleDeviceChange;
            SubscribeGameplayEvents();
            RefreshActiveGamepad();
        }

        private void OnDisable()
        {
            InputSystem.onDeviceChange -= HandleDeviceChange;
            UnsubscribeGameplayEvents();
            ClearAllFeedbackImmediate();
        }

        private void OnDestroy()
        {
            ClearAllFeedbackImmediate();
        }

        private void OnApplicationQuit()
        {
            ClearAllFeedbackImmediate();
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus)
            {
                ClearAllFeedbackImmediate();
            }
            else
            {
                _hasSentInitialState = false;
            }
        }

        private void SubscribeGameplayEvents()
        {
            if (playerController != null)
            {
                playerController.OnLanded -= HandleLanded;
                playerController.OnLanded += HandleLanded;
            }
            if (feelAudio != null)
            {
                feelAudio.OnFootstep -= HandleFootstep;
                feelAudio.OnFootstep += HandleFootstep;
                feelAudio.OnHardBrake -= HandleHardBrake;
                feelAudio.OnHardBrake += HandleHardBrake;
            }
            if (traversalController != null)
            {
                traversalController.OnTraversalStarted -= HandleTraversalStarted;
                traversalController.OnTraversalStarted += HandleTraversalStarted;
                traversalController.OnTraversalCompleted -= HandleTraversalCompleted;
                traversalController.OnTraversalCompleted += HandleTraversalCompleted;
            }
        }

        private void UnsubscribeGameplayEvents()
        {
            if (playerController != null)
                playerController.OnLanded -= HandleLanded;
            if (feelAudio != null)
            {
                feelAudio.OnFootstep -= HandleFootstep;
                feelAudio.OnHardBrake -= HandleHardBrake;
            }
            if (traversalController != null)
            {
                traversalController.OnTraversalStarted -= HandleTraversalStarted;
                traversalController.OnTraversalCompleted -= HandleTraversalCompleted;
            }
        }

        private void HandleDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (device is not Gamepad) return;

            switch (change)
            {
                case InputDeviceChange.Added:
                case InputDeviceChange.Removed:
                case InputDeviceChange.Reconnected:
                case InputDeviceChange.Disconnected:
                case InputDeviceChange.Enabled:
                case InputDeviceChange.Disabled:
                    RefreshActiveGamepad();
                    break;
            }
        }

        private void RefreshActiveGamepad()
        {
            Gamepad previous = _activeGamepad;
            Gamepad chosen = null;

            // Prioritize DualSense > DualShock > Gamepad.current > any Gamepad
            var all = Gamepad.all;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] is DualSenseGamepadHID ds)
                {
                    chosen = ds;
                    break;
                }
            }

            if (chosen == null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i] is DualShockGamepad dsh)
                    {
                        chosen = dsh;
                        break;
                    }
                }
            }

            if (chosen == null)
                chosen = Gamepad.current ?? (all.Count > 0 ? all[0] : null);

            _activeGamepad = chosen;
            _activeDualSense = chosen as DualSenseGamepadHID;
            _activeDualShock = chosen as DualShockGamepad;
            _isDualSenseEdge = false;
            _isBluetooth = false;
            _hidOutputReportSize = UsbReportLength;
            _hasSentInitialState = false;

            if (_activeDualSense != null)
            {
                ParseDualSenseCapabilities(_activeDualSense, out _isDualSenseEdge, out _isBluetooth, out _hidOutputReportSize);
                if (_activeDualSense.added)
                    _activeDualSense.MakeCurrent();
            }
            else if (_activeGamepad != null && _activeGamepad.added)
            {
                _activeGamepad.MakeCurrent();
            }

            if (previous != _activeGamepad)
            {
                if (_activeGamepad == null)
                {
                    _currentLowMotor = 0f;
                    _currentHighMotor = 0f;
                    _currentLeftTrigger = AdaptiveTriggerConfig.Off;
                    _currentRightTrigger = AdaptiveTriggerConfig.Off;
                    _isUsingGamepad = false;
                }
                OnGamepadConnectionChanged?.Invoke(_activeGamepad);
            }
        }

        public void TriggerRumblePulse(float lowFrequency, float highFrequency, float durationSeconds)
        {
            if (!enableHaptics || durationSeconds <= 0f) return;

            float low = Mathf.Clamp01(lowFrequency) * hapticIntensity;
            float high = Mathf.Clamp01(highFrequency) * hapticIntensity;
            if (low <= 0.001f && high <= 0.001f) return;

            int slot = -1;
            float smallestRemaining = float.MaxValue;
            for (int i = 0; i < MaxActivePulses; i++)
            {
                if (_pulses[i].Remaining <= 0f)
                {
                    slot = i;
                    break;
                }
                if (_pulses[i].Remaining < smallestRemaining)
                {
                    smallestRemaining = _pulses[i].Remaining;
                    slot = i;
                }
            }

            _pulses[slot] = new RumblePulse
            {
                Low = low,
                High = high,
                Remaining = durationSeconds,
                TotalDuration = durationSeconds
            };
        }

        public void SetLeftTriggerOverride(AdaptiveTriggerConfig? config) => _leftTriggerOverride = config;
        public void SetRightTriggerOverride(AdaptiveTriggerConfig? config) => _rightTriggerOverride = config;
        public void SetLightBarOverride(Color? color) => _lightBarOverride = color;

        public void ClearAllFeedbackImmediate()
        {
            for (int i = 0; i < MaxActivePulses; i++)
                _pulses[i].Remaining = 0f;

            _currentLowMotor = 0f;
            _currentHighMotor = 0f;
            _currentLeftTrigger = AdaptiveTriggerConfig.Off;
            _currentRightTrigger = AdaptiveTriggerConfig.Off;
            _impactFlash = 0f;

            if (_activeDualSense != null && _activeDualSense.added)
            {
                SendDualSenseReport(0f, 0f, Color.black, AdaptiveTriggerConfig.Off, AdaptiveTriggerConfig.Off);
            }
            else if (_activeDualShock is DualShock4GamepadHID ds4 && ds4.added)
            {
                ds4.SetMotorSpeedsAndLightBarColor(0f, 0f, Color.black);
            }
            else if (_activeGamepad != null && _activeGamepad.added)
            {
                _activeGamepad.SetMotorSpeeds(0f, 0f);
            }

            _lastSentLow = 0f;
            _lastSentHigh = 0f;
            _lastSentColor = Color.black;
            _lastSentLeftTrigger = AdaptiveTriggerConfig.Off;
            _lastSentRightTrigger = AdaptiveTriggerConfig.Off;
        }

        private void HandleLanded(float impactSpeed)
        {
            float weight = Mathf.Clamp01(Mathf.InverseLerp(2.8f, 13f, impactSpeed));
            if (weight < 0.05f) return;

            float low = Mathf.Lerp(0.15f, 0.85f, weight);
            float high = Mathf.Lerp(0.10f, 0.60f, weight);
            float dur = Mathf.Lerp(0.09f, 0.22f, weight);
            TriggerRumblePulse(low, high, dur);
            _impactFlash = Mathf.Max(_impactFlash, Mathf.Lerp(0.25f, 1.0f, weight));
        }

        private void HandleFootstep(float intensity, bool isLeftFoot)
        {
            if (intensity < 0.12f) return;
            TriggerRumblePulse(intensity * 0.08f, intensity * 0.14f, 0.045f);
        }

        private void HandleHardBrake()
        {
            TriggerRumblePulse(0.28f, 0.42f, 0.15f);
        }

        private void HandleTraversalStarted(PlayerTraversalController.TraversalType type)
        {
            TriggerRumblePulse(0.30f, 0.45f, 0.10f);
            _impactFlash = Mathf.Max(_impactFlash, 0.5f);
        }

        private void HandleTraversalCompleted(PlayerTraversalController.TraversalType type)
        {
            TriggerRumblePulse(0.18f, 0.25f, 0.08f);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            UpdateActiveInputDeviceFlag();
            UpdateRumblePulses(dt);
            UpdateLightBarColor(dt);
            UpdateAdaptiveTriggers();

            _sendCooldown -= dt;
            if (_sendCooldown <= 0f)
            {
                FlushOutputIfNeeded();
                _sendCooldown = 1f / Mathf.Max(10f, hidUpdateRateHz);
            }
        }

        private void UpdateActiveInputDeviceFlag()
        {
            if (_activeGamepad != null && _activeGamepad.added)
            {
                bool gpActive = _activeGamepad.leftStick.ReadValue().sqrMagnitude > 0.04f
                                || _activeGamepad.rightStick.ReadValue().sqrMagnitude > 0.04f
                                || _activeGamepad.buttonSouth.wasPressedThisFrame
                                || _activeGamepad.buttonEast.wasPressedThisFrame
                                || _activeGamepad.buttonWest.wasPressedThisFrame
                                || _activeGamepad.buttonNorth.wasPressedThisFrame
                                || _activeGamepad.leftShoulder.wasPressedThisFrame
                                || _activeGamepad.rightShoulder.wasPressedThisFrame
                                || _activeGamepad.leftStickButton.wasPressedThisFrame
                                || _activeGamepad.dpad.ReadValue().sqrMagnitude > 0.1f;
                if (gpActive)
                {
                    _isUsingGamepad = true;
                    return;
                }
            }

            var kb = Keyboard.current;
            var mouse = Mouse.current;
            bool kbmActive = (kb != null && kb.anyKey.wasPressedThisFrame)
                             || (mouse != null && mouse.delta.ReadValue().sqrMagnitude > 4f);
            if (kbmActive)
                _isUsingGamepad = false;
        }

        private void UpdateRumblePulses(float dt)
        {
            if (!enableHaptics)
            {
                _currentLowMotor = 0f;
                _currentHighMotor = 0f;
                return;
            }

            float peakLow = 0f;
            float peakHigh = 0f;

            for (int i = 0; i < MaxActivePulses; i++)
            {
                if (_pulses[i].Remaining <= 0f) continue;
                float env = Mathf.Clamp01(_pulses[i].Remaining / Mathf.Max(_pulses[i].TotalDuration, 0.001f));
                peakLow = Mathf.Max(peakLow, _pulses[i].Low * env);
                peakHigh = Mathf.Max(peakHigh, _pulses[i].High * env);
                _pulses[i].Remaining -= dt;
            }

            _currentLowMotor = Mathf.Clamp01(peakLow);
            _currentHighMotor = Mathf.Clamp01(peakHigh);
        }

        private void UpdateLightBarColor(float dt)
        {
            if (!enableLightBar)
            {
                _currentLightBarColor = Color.black;
                _impactFlash = 0f;
                return;
            }

            _impactFlash = Mathf.MoveTowards(_impactFlash, 0f, dt * 4.5f);

            Color targetColor;
            if (_lightBarOverride.HasValue)
            {
                targetColor = _lightBarOverride.Value;
            }
            else if (traversalController != null && traversalController.IsTraversing)
            {
                targetColor = traversalColor;
            }
            else if (playerController != null && playerController.IsSprinting)
            {
                targetColor = sprintColor;
            }
            else if (playerController != null && playerController.IsCrouching)
            {
                targetColor = crouchColor;
            }
            else
            {
                targetColor = idleWalkColor;
            }

            if (_impactFlash > 0.001f)
                targetColor = Color.Lerp(targetColor, impactFlashColor, _impactFlash);

            _currentLightBarColor = Color.Lerp(_currentLightBarColor, targetColor, Mathf.Clamp01(dt * 8f));
        }

        private void UpdateAdaptiveTriggers()
        {
            if (!enableAdaptiveTriggers)
            {
                _currentLeftTrigger = AdaptiveTriggerConfig.Off;
                _currentRightTrigger = AdaptiveTriggerConfig.Off;
                return;
            }

            if (_leftTriggerOverride.HasValue)
            {
                _currentLeftTrigger = _leftTriggerOverride.Value;
            }
            else if (traversalController != null && traversalController.IsTraversing)
            {
                _currentLeftTrigger = AdaptiveTriggerConfig.Continuous(0x28, (byte)Mathf.RoundToInt(triggerStrengthScale * 115f));
            }
            else
            {
                _currentLeftTrigger = AdaptiveTriggerConfig.Off;
            }

            if (_rightTriggerOverride.HasValue)
            {
                _currentRightTrigger = _rightTriggerOverride.Value;
            }
            else if (traversalController != null && traversalController.IsTraversing)
            {
                _currentRightTrigger = AdaptiveTriggerConfig.Continuous(0x28, (byte)Mathf.RoundToInt(triggerStrengthScale * 115f));
            }
            else if (playerController != null && playerController.IsSprinting)
            {
                _currentRightTrigger = AdaptiveTriggerConfig.Continuous(0x55, (byte)Mathf.RoundToInt(triggerStrengthScale * 65f));
            }
            else
            {
                _currentRightTrigger = AdaptiveTriggerConfig.Off;
            }
        }

        private void FlushOutputIfNeeded()
        {
            if (_activeGamepad == null || !_activeGamepad.added) return;

            bool motorsChanged = Mathf.Abs(_currentLowMotor - _lastSentLow) > 0.01f
                                 || Mathf.Abs(_currentHighMotor - _lastSentHigh) > 0.01f;
            bool colorChanged = Mathf.Abs(_currentLightBarColor.r - _lastSentColor.r) > 0.01f
                                || Mathf.Abs(_currentLightBarColor.g - _lastSentColor.g) > 0.01f
                                || Mathf.Abs(_currentLightBarColor.b - _lastSentColor.b) > 0.01f;
            bool triggersChanged = _currentLeftTrigger != _lastSentLeftTrigger
                                   || _currentRightTrigger != _lastSentRightTrigger;

            if (_hasSentInitialState && !motorsChanged && !colorChanged && !triggersChanged)
                return;

            if (_activeDualSense != null)
            {
                SendDualSenseReport(_currentLowMotor, _currentHighMotor, _currentLightBarColor, _currentLeftTrigger, _currentRightTrigger);
            }
            else if (_activeDualShock is DualShock4GamepadHID ds4)
            {
                ds4.SetMotorSpeedsAndLightBarColor(_currentLowMotor, _currentHighMotor, _currentLightBarColor);
            }
            else
            {
                _activeGamepad.SetMotorSpeeds(_currentLowMotor, _currentHighMotor);
            }

            _lastSentLow = _currentLowMotor;
            _lastSentHigh = _currentHighMotor;
            _lastSentColor = _currentLightBarColor;
            _lastSentLeftTrigger = _currentLeftTrigger;
            _lastSentRightTrigger = _currentRightTrigger;
            _hasSentInitialState = true;
        }

        private bool SendDualSenseReport(
            float lowMotor,
            float highMotor,
            Color color,
            AdaptiveTriggerConfig leftTrigger,
            AdaptiveTriggerConfig rightTrigger)
        {
            if (_activeDualSense == null || !_activeDualSense.added) return false;

            Array.Clear(_payloadBuffer, 0, PayloadLength);
            // enableFlags1: 0x01 legacy rumble | 0x02 haptics override | 0x04 right trigger | 0x08 left trigger
            _payloadBuffer[0] = 0x01 | 0x02 | 0x04 | 0x08;
            // enableFlags2: 0x04 light bar LEDs
            _payloadBuffer[1] = 0x04;
            _payloadBuffer[2] = ToByte(highMotor);
            _payloadBuffer[3] = ToByte(lowMotor);

            // R2 effect block [10..20], L2 effect block [21..31]
            rightTrigger.WriteTo(_payloadBuffer, 10);
            leftTrigger.WriteTo(_payloadBuffer, 21);

            _payloadBuffer[44] = ToByte(color.r);
            _payloadBuffer[45] = ToByte(color.g);
            _payloadBuffer[46] = ToByte(color.b);

            try
            {
                if (_isBluetooth)
                {
                    byte tag1 = (byte)((++_btSequenceId & 0x0F) << 4);
                    const byte tag2 = 0x10;

                    Array.Clear(_btCrcBuffer, 0, _btCrcBuffer.Length);
                    _btCrcBuffer[0] = 0x31;
                    _btCrcBuffer[1] = tag1;
                    _btCrcBuffer[2] = tag2;
                    Array.Copy(_payloadBuffer, 0, _btCrcBuffer, 3, PayloadLength);
                    uint crc = ComputeBluetoothCrc32(_btCrcBuffer, 74);

                    var cmd = DualSenseBluetoothOutputCommand.Create(tag1, tag2, _payloadBuffer, crc, Mathf.Clamp(_hidOutputReportSize, BtReportLength, BtReportLength));
                    return _activeDualSense.ExecuteCommand(ref cmd) >= 0;
                }
                else
                {
                    var cmd = DualSenseUsbOutputCommand.Create(_payloadBuffer, Mathf.Clamp(_hidOutputReportSize, UsbReportLength, UsbReportLength));
                    return _activeDualSense.ExecuteCommand(ref cmd) >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private static byte ToByte(float normalized)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(normalized * 255f), 0, 255);
        }

        private static void ParseDualSenseCapabilities(
            DualSenseGamepadHID device,
            out bool isEdge,
            out bool isBluetooth,
            out int outputReportSize)
        {
            isEdge = false;
            isBluetooth = false;
            outputReportSize = UsbReportLength;

            string product = device.description.product ?? string.Empty;
            if (product.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) >= 0)
                isEdge = true;

            string caps = device.description.capabilities;
            if (string.IsNullOrEmpty(caps)) return;

            int pid = ExtractJsonInt(caps, "\"productId\"");
            if (pid == 0xDF2)
                isEdge = true;

            int outSize = ExtractJsonInt(caps, "\"outputReportSize\"");
            if (outSize >= BtReportLength)
            {
                isBluetooth = true;
                outputReportSize = BtReportLength;
            }
            else if (outSize >= UsbReportLength)
            {
                isBluetooth = false;
                outputReportSize = outSize;
            }
        }

        private static int ExtractJsonInt(string json, string key)
        {
            int idx = json.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return -1;

            idx = json.IndexOf(':', idx + key.Length);
            if (idx < 0) return -1;
            idx++;

            while (idx < json.Length && (json[idx] == ' ' || json[idx] == '\t' || json[idx] == '"'))
                idx++;

            int start = idx;
            while (idx < json.Length && char.IsDigit(json[idx]))
                idx++;

            if (idx > start && int.TryParse(json.Substring(start, idx - start), out int val))
                return val;
            return -1;
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((c & 1u) != 0u)
                        c = 0xEDB88320u ^ (c >> 1);
                    else
                        c >>= 1;
                }
                table[i] = c;
            }
            return table;
        }

        private static uint ComputeBluetoothCrc32(byte[] reportBytes, int count)
        {
            // Seed with HID BT output report header prefix 0xA2 per Sony DualSense spec
            uint crc = 0xFFFFFFFFu;
            crc = Crc32Table[(crc ^ 0xA2u) & 0xFFu] ^ (crc >> 8);
            for (int i = 0; i < count; i++)
            {
                crc = Crc32Table[(crc ^ reportBytes[i]) & 0xFFu] ^ (crc >> 8);
            }
            return ~crc;
        }

        [StructLayout(LayoutKind.Explicit, Size = PayloadLength)]
        private struct DualSenseSafePayload
        {
            [FieldOffset(0)] public byte enableFlags1;
            [FieldOffset(1)] public byte enableFlags2;
            [FieldOffset(2)] public byte highFrequencyMotorSpeed;
            [FieldOffset(3)] public byte lowFrequencyMotorSpeed;

            // Right Trigger (R2) effect block [10..20]
            [FieldOffset(10)] public byte r2_0;
            [FieldOffset(11)] public byte r2_1;
            [FieldOffset(12)] public byte r2_2;
            [FieldOffset(13)] public byte r2_3;
            [FieldOffset(14)] public byte r2_4;
            [FieldOffset(15)] public byte r2_5;
            [FieldOffset(16)] public byte r2_6;
            [FieldOffset(17)] public byte r2_7;
            [FieldOffset(18)] public byte r2_8;
            [FieldOffset(19)] public byte r2_9;
            [FieldOffset(20)] public byte r2_10;

            // Left Trigger (L2) effect block [21..31]
            [FieldOffset(21)] public byte l2_0;
            [FieldOffset(22)] public byte l2_1;
            [FieldOffset(23)] public byte l2_2;
            [FieldOffset(24)] public byte l2_3;
            [FieldOffset(25)] public byte l2_4;
            [FieldOffset(26)] public byte l2_5;
            [FieldOffset(27)] public byte l2_6;
            [FieldOffset(28)] public byte l2_7;
            [FieldOffset(29)] public byte l2_8;
            [FieldOffset(30)] public byte l2_9;
            [FieldOffset(31)] public byte l2_10;

            [FieldOffset(44)] public byte redColor;
            [FieldOffset(45)] public byte greenColor;
            [FieldOffset(46)] public byte blueColor;

            public static DualSenseSafePayload FromBuffer(byte[] buf)
            {
                return new DualSenseSafePayload
                {
                    enableFlags1 = buf[0],
                    enableFlags2 = buf[1],
                    highFrequencyMotorSpeed = buf[2],
                    lowFrequencyMotorSpeed = buf[3],
                    r2_0 = buf[10], r2_1 = buf[11], r2_2 = buf[12], r2_3 = buf[13], r2_4 = buf[14], r2_5 = buf[15],
                    r2_6 = buf[16], r2_7 = buf[17], r2_8 = buf[18], r2_9 = buf[19], r2_10 = buf[20],
                    l2_0 = buf[21], l2_1 = buf[22], l2_2 = buf[23], l2_3 = buf[24], l2_4 = buf[25], l2_5 = buf[26],
                    l2_6 = buf[27], l2_7 = buf[28], l2_8 = buf[29], l2_9 = buf[30], l2_10 = buf[31],
                    redColor = buf[44],
                    greenColor = buf[45],
                    blueColor = buf[46]
                };
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = kSize)]
        private struct DualSenseUsbOutputCommand : IInputDeviceCommandInfo
        {
            public static FourCC Type => new FourCC('H', 'I', 'D', 'O');
            public FourCC typeStatic => Type;
            private const int kSize = InputDeviceCommand.BaseCommandSize + UsbReportLength;

            [FieldOffset(0)] public InputDeviceCommand baseCommand;
            [FieldOffset(InputDeviceCommand.BaseCommandSize + 0)] public byte reportId;
            [FieldOffset(InputDeviceCommand.BaseCommandSize + 1)] public DualSenseSafePayload payload;

            public static DualSenseUsbOutputCommand Create(byte[] payloadBytes, int reportSize)
            {
                return new DualSenseUsbOutputCommand
                {
                    baseCommand = new InputDeviceCommand(Type, InputDeviceCommand.BaseCommandSize + reportSize),
                    reportId = 0x02,
                    payload = DualSenseSafePayload.FromBuffer(payloadBytes)
                };
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = kSize)]
        private struct DualSenseBluetoothOutputCommand : IInputDeviceCommandInfo
        {
            public static FourCC Type => new FourCC('H', 'I', 'D', 'O');
            public FourCC typeStatic => Type;
            private const int kSize = InputDeviceCommand.BaseCommandSize + BtReportLength;

            [FieldOffset(0)] public InputDeviceCommand baseCommand;
            [FieldOffset(InputDeviceCommand.BaseCommandSize + 0)] public byte reportId;
            [FieldOffset(InputDeviceCommand.BaseCommandSize + 1)] public byte tag1;
            [FieldOffset(InputDeviceCommand.BaseCommandSize + 2)] public byte tag2;
            [FieldOffset(InputDeviceCommand.BaseCommandSize + 3)] public DualSenseSafePayload payload;
            [FieldOffset(InputDeviceCommand.BaseCommandSize + 74)] public uint crc32;

            public static DualSenseBluetoothOutputCommand Create(byte tag1, byte tag2, byte[] payloadBytes, uint crc32, int reportSize)
            {
                return new DualSenseBluetoothOutputCommand
                {
                    baseCommand = new InputDeviceCommand(Type, InputDeviceCommand.BaseCommandSize + reportSize),
                    reportId = 0x31,
                    tag1 = tag1,
                    tag2 = tag2,
                    payload = DualSenseSafePayload.FromBuffer(payloadBytes),
                    crc32 = crc32
                };
            }
        }
    }
}
