using System;
using HarmonyLib;
using Rewired;
using UnityEngine;

namespace ModMenu
{
    // While the menu is open, the game and other mods see no keyboard/mouse input. Controllers pass through.
    // Only Unity's legacy Input API and Rewired are covered; IMGUI (the menu itself) reads OS events and is unaffected.
    static class InputBlock
    {
        static bool active;
        static Vector3 frozenMouse;
        static bool rewiredKeyboardWas, rewiredMouseWas;

        public static bool Bypass; // set while the menu itself reads Input
        static bool Blocking => active && !Bypass;

        public static void Init(Harmony h) => h.PatchAll(typeof(InputBlock));

        public static void Set(bool on)
        {
            if (on == active) return;
            if (on) frozenMouse = Input.mousePosition;
            active = on;
            try
            {
                if (!ReInput.isReady) return;
                var c = ReInput.controllers;
                if (on)
                {
                    rewiredKeyboardWas = c.Keyboard.enabled;
                    rewiredMouseWas = c.Mouse.enabled;
                    c.Keyboard.enabled = c.Mouse.enabled = false;
                }
                else
                {
                    c.Keyboard.enabled = rewiredKeyboardWas;
                    c.Mouse.enabled = rewiredMouseWas;
                }
            }
            catch (Exception e) { Debug.LogWarning("[Mod Menu] Rewired keyboard/mouse toggle failed: " + e.Message); }
        }

        static bool IsJoystick(KeyCode k) => k >= KeyCode.JoystickButton0;
        static bool IsJoystick(string name) => name != null && name.StartsWith("joystick", StringComparison.OrdinalIgnoreCase);

        static bool AnyJoystick(Func<KeyCode, bool> test)
        {
            for (var k = KeyCode.JoystickButton0; k <= KeyCode.Joystick8Button19; k++)
                if (test(k)) return true;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.GetKey), typeof(KeyCode))]
        [HarmonyPatch(typeof(Input), nameof(Input.GetKeyDown), typeof(KeyCode))]
        [HarmonyPatch(typeof(Input), nameof(Input.GetKeyUp), typeof(KeyCode))]
        static bool KeyCodePrefix(KeyCode key, ref bool __result)
        {
            if (!Blocking || IsJoystick(key)) return true;
            __result = false;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.GetKey), typeof(string))]
        [HarmonyPatch(typeof(Input), nameof(Input.GetKeyDown), typeof(string))]
        [HarmonyPatch(typeof(Input), nameof(Input.GetKeyUp), typeof(string))]
        static bool KeyNamePrefix(string name, ref bool __result)
        {
            if (!Blocking || IsJoystick(name)) return true;
            __result = false;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.GetMouseButton))]
        [HarmonyPatch(typeof(Input), nameof(Input.GetMouseButtonDown))]
        [HarmonyPatch(typeof(Input), nameof(Input.GetMouseButtonUp))]
        static bool MouseButtonPrefix(ref bool __result)
        {
            if (!Blocking) return true;
            __result = false;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.anyKey), MethodType.Getter)]
        static bool AnyKeyPrefix(ref bool __result)
        {
            if (!Blocking) return true;
            __result = AnyJoystick(Input.GetKey);
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.anyKeyDown), MethodType.Getter)]
        static bool AnyKeyDownPrefix(ref bool __result)
        {
            if (!Blocking) return true;
            __result = AnyJoystick(Input.GetKeyDown);
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.GetAxis))]
        [HarmonyPatch(typeof(Input), nameof(Input.GetAxisRaw))]
        static bool AxisPrefix(string axisName, ref float __result)
        {
            if (!Blocking || axisName == null || !axisName.StartsWith("mouse", StringComparison.OrdinalIgnoreCase)) return true;
            __result = 0f;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.mousePosition), MethodType.Getter)]
        static bool MousePositionPrefix(ref Vector3 __result)
        {
            if (!Blocking) return true;
            __result = frozenMouse;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.mouseScrollDelta), MethodType.Getter)]
        static bool ScrollPrefix(ref Vector2 __result)
        {
            if (!Blocking) return true;
            __result = Vector2.zero;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Input), nameof(Input.inputString), MethodType.Getter)]
        static bool InputStringPrefix(ref string __result)
        {
            if (!Blocking) return true;
            __result = "";
            return false;
        }
    }
}
