using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ReplayMod
{
    // In-replay controls: keys plus an IMGUI panel (Tab).
    internal static class ReplayUI
    {
        public enum Grid { Off, Thirds, Golden, Center, Safe, Wide, Vertical, Horizon }

        public static bool CursorFree;
        public static bool MouseOverPanel;
        public static Grid GridMode = Grid.Off;
        public static bool ShowStatus = true;
        public static bool CombatHud;
        public static bool GuideHidden;
        // A text field in the menu has the keyboard: the camera and hotkeys leave the letters alone.
        public static bool Typing { get; private set; }

        private static readonly float[] Speeds = { 0.01f, 0.05f, 0.1f, 0.25f, 0.5f, 1f, 2f, 4f, 10f };
        private static Rect _panel = new Rect(20, 60, 360, 640);
        private static Vector2 _scroll, _weatherScroll;
        private static List<string> _weathers;
        private static bool _confirmClear, _confirmExit;
        private static float _panelW = 360f, _panelH = 640f;
        private static GUIStyle _label;

        public static void HandleKeys()
        {
            // Nothing happens behind the pause menu, and an export started now would film it.
            if (Menu.IsVisible()) return;
            // F10 starts or cancels an export; while exporting, nothing else may touch the replay.
            if (ZInput.GetKeyDown(KeyCode.F10, false)) StartExport();
            if (Exporter.Busy) return;
            if (_queued != null)
            {
                System.Action run = _queued;
                _queued = null;
                run();
            }
            // Keys that were deleted or replaced since they were selected.
            if (_picked.Count > 0) _picked.IntersectWith(CameraPath.Keys);
            if (Typing) return;
            if (ZInput.GetKeyDown(KeyCode.F9, false)) Screenshot();
            if (ZInput.GetKeyDown(KeyCode.Tab, false)) CursorFree = !CursorFree;
            if (ZInput.GetKeyDown(KeyCode.Space, false)) TogglePause();
            if (ZInput.GetKeyDown(KeyCode.Backspace, false)) ReplaySession.Seek(0f);
            float jump = ZInput.GetKey(KeyCode.LeftShift, false) ? 30f : 5f;
            if (RepeatKey(KeyCode.LeftArrow, 0.12f)) ReplaySession.Seek(ReplaySession.T - jump);
            if (RepeatKey(KeyCode.RightArrow, 0.12f)) ReplaySession.Seek(ReplaySession.T + jump);
            if (ZInput.GetKeyDown(KeyCode.UpArrow, false)) StepSpeed(1);
            if (ZInput.GetKeyDown(KeyCode.DownArrow, false)) StepSpeed(-1);
            // G tapped: next guide (or back from hidden). G held: hide or show the guide, and it stays that way.
            if (ZInput.GetKeyDown(KeyCode.G, false))
            {
                _gDownAt = Time.unscaledTime;
                _gHeld = false;
            }
            if (_gDownAt >= 0f && !_gHeld && Time.unscaledTime - _gDownAt >= GridHoldTime)
            {
                _gHeld = true;
                GuideHidden = !GuideHidden;
                Toast(GuideHidden ? "Guide hidden (hold G to show it)" : "Guide shown");
            }
            if (ZInput.GetKeyUp(KeyCode.G, false))
            {
                if (_gDownAt >= 0f && !_gHeld)
                {
                    if (GuideHidden) GuideHidden = false;
                    else GridMode = (Grid)(((int)GridMode + 1) % System.Enum.GetValues(typeof(Grid)).Length);
                }
                _gDownAt = -1f;
            }
            if (ZInput.GetKeyDown(KeyCode.O, false)) FreeCam.UseOriginal = !FreeCam.UseOriginal;
            if (ZInput.GetKeyDown(KeyCode.H, false)) ReplaySession.UseHiFi = !ReplaySession.UseHiFi;
            // Camera path
            if (ZInput.GetKeyDown(KeyCode.K, false)) AddKeyHere();
            if (ZInput.GetKeyDown(KeyCode.Delete, false)) DeleteKeys();
            bool ctrlHeld = ZInput.GetKey(KeyCode.LeftControl, false) || ZInput.GetKey(KeyCode.RightControl, false);
            bool shiftHeld = ZInput.GetKey(KeyCode.LeftShift, false) || ZInput.GetKey(KeyCode.RightShift, false);
            // The game's own Ctrl+F3 only hears the left Ctrl.
            if (Hud.instance && ZInput.GetKey(KeyCode.RightControl, false) && !ZInput.GetKey(KeyCode.LeftControl, false) && ZInput.GetKeyDown(KeyCode.F3, false)) Hud.instance.m_userHidden = !Hud.instance.m_userHidden;
            if (ctrlHeld && ZInput.GetKeyDown(KeyCode.Z, false))
            {
                if (shiftHeld) RedoEdit();
                else UndoEdit();
            }
            if (ctrlHeld && ZInput.GetKeyDown(KeyCode.Y, false)) RedoEdit();
            if (ZInput.GetKeyDown(KeyCode.J, false)) ToggleAttach(ZInput.GetKey(KeyCode.LeftShift, false) ? FreeCam.AttachMode.Mount : FreeCam.AttachMode.Follow);
            if (ZInput.GetKeyDown(KeyCode.L, false)) ToggleLook();
            if (ZInput.GetKeyDown(KeyCode.U, false)) HideAimed();
            // One frame at a time, at the export frame rate.
            if (RepeatKey(KeyCode.Comma, 0.05f)) StepFrame(-1);
            if (RepeatKey(KeyCode.Period, 0.05f)) StepFrame(1);
            if (ZInput.GetKeyDown(KeyCode.P, false)) CameraPath.Follow = !CameraPath.Follow;
            if (ctrlHeld && ZInput.GetKeyDown(KeyCode.C, false)) CopyKey();
            if (ctrlHeld && ZInput.GetKeyDown(KeyCode.V, false)) PasteKey();
            if (!ctrlHeld && ZInput.GetKeyDown(KeyCode.V, false)) CameraPath.Show = !CameraPath.Show;
            if (ZInput.GetKeyDown(KeyCode.B, false)) ToggleAttach(FreeCam.AttachMode.Orbit);
            if (ZInput.GetKeyDown(KeyCode.N, false)) ToggleTake();
            if (FreeCam.Take != null && ReplaySession.T >= ReplaySession.Duration) ToggleTake();
            // While playing, the key just passed is a moment behind the playhead: skip it, or [ seems to do nothing.
            // With Shift: the first or last key.
            bool toEnd = shiftHeld && CameraPath.Keys.Count > 0;
            if (RepeatKey(KeyCode.LeftBracket, 0.2f)) ReplaySession.Seek(toEnd ? CameraPath.Keys[0].t : CameraPath.Neighbor(ReplaySession.T - (ReplaySession.Paused ? 0f : 0.5f), -1));
            if (RepeatKey(KeyCode.RightBracket, 0.2f)) ReplaySession.Seek(toEnd ? CameraPath.Keys[CameraPath.Keys.Count - 1].t : CameraPath.Neighbor(ReplaySession.T, 1));
            if (ZInput.GetKeyDown(KeyCode.T, false)) ShowStatus = !ShowStatus;
            // Bookmarks: Ctrl+1..9 saves the camera pose, 1..9 jumps back to it.
            bool ctrl = ZInput.GetKey(KeyCode.LeftControl, false) || ZInput.GetKey(KeyCode.RightControl, false);
            for (int i = 0; i < 9; i++)
            {
                if (!ZInput.GetKeyDown(KeyCode.Alpha1 + i, false)) continue;
                if (ctrl)
                {
                    CameraPath.SetBookmark(i, FreeCam.Pos, FreeCam.Yaw, FreeCam.Pitch, FreeCam.Roll, FreeCam.Fov);
                    Toast($"Bookmark {i + 1} saved");
                }
                else if (CameraPath.GetBookmark(i) is CameraPath.Key b) MoveCameraTo(b);
            }
        }

        private const float GridHoldTime = 0.25f;
        private static float _gDownAt = -1f;
        private static bool _gHeld;

        // Selected keys (Shift+click adds or removes one): they move and delete together. A plain click keeps the
        // selection, so a stray one doesn't lose it: deselecting all takes a double-click on nothing.
        private static readonly HashSet<CameraPath.Key> _picked = new HashSet<CameraPath.Key>();

        public static bool IsPicked(CameraPath.Key k) => _picked.Contains(k);
        // The one key shown in white: the one being dragged, or else the nearest that the playhead is on. Or null.
        public static CameraPath.Key CurrentKey()
        {
            int on = CameraPath.Nearest(ReplaySession.T, 0.05f);
            return _dragKey ?? (on >= 0 ? CameraPath.Keys[on] : null);
        }

        private static void DeleteKeys()
        {
            if (_picked.Count == 0)
            {
                CameraPath.RemoveNearest(ReplaySession.T, 0.5f);
                return;
            }
            CameraPath.RemoveKeys(_picked);
            _picked.Clear();
        }

        private static readonly float[] MoveSteps = { 0.1f, 0.5f, 1f, 5f };
        private static float _moveStep = 0.5f, _movedAt = -1f;

        // Moves the selected keys together, along the camera's heading but level.
        private static void MovePicked(Vector3 dir)
        {
            if (_picked.Count == 0) return;
            // Holding a button, or clicking it quickly, is one step to undo.
            if (Time.unscaledTime - _movedAt > 0.5f) CameraPath.Snapshot(_picked.Count > 1 ? $"move {_picked.Count} keys" : "move key");
            _movedAt = Time.unscaledTime;
            CameraPath.MoveKeys(_picked, Quaternion.Euler(0f, FreeCam.Yaw, 0f) * dir * _moveStep);
            CameraPath.Changed();
        }

        // Which camera key the playhead is on or between.
        private static string KeyText()
        {
            int count = CameraPath.Keys.Count;
            if (count == 0) return "";
            int on = CameraPath.Nearest(ReplaySession.T, 0.05f);
            if (on >= 0) return $"KEY {on + 1} of {count}";
            int seg = CameraPath.SegmentAt(ReplaySession.T);
            return seg < 0 ? $"before key 1 of {count}" : seg >= count - 1 ? $"after key {count} of {count}" : $"between keys {seg + 1} and {seg + 2} of {count}";
        }

        // Held keys and buttons: once at once, then after a moment over and over.
        private static readonly Dictionary<int, float> _repeat = new Dictionary<int, float>();
        private static System.Action _queued;

        private static bool Repeats(int id, bool held, float every)
        {
            if (!held)
            {
                _repeat.Remove(id);
                return false;
            }
            float now = Time.unscaledTime;
            if (!_repeat.TryGetValue(id, out float next))
            {
                _repeat[id] = now + 0.35f;
                return true;
            }
            if (now < next) return false;
            _repeat[id] = now + every;
            return true;
        }

        private static bool RepeatKey(KeyCode key, float every) => Repeats((int)key, ZInput.GetKey(key, false), every);

        // RepeatButton reports being held during repaints, when changing the replay would change this
        // event's layout, so the action waits for the next Update.
        private static void HeldButton(string label, System.Action action, float every = 0.12f)
        {
            bool held = Ui.RepeatButton(label);
            if (Event.current.type == EventType.Repaint && Repeats(label.GetHashCode(), held, every)) _queued = action;
        }

        private static CameraPath.Key _clipboard;

        private static void CopyKey()
        {
            int i = CameraPath.Nearest(ReplaySession.T, 0.5f);
            if (i < 0)
            {
                Toast("No key near the playhead to copy");
                return;
            }
            _clipboard = CameraPath.Keys[i].Clone();
            Toast($"Key {i + 1} copied");
        }

        private static void PasteKey()
        {
            if (_clipboard == null)
            {
                Toast("Copy a key first (Ctrl+C)");
                return;
            }
            CameraPath.AddKey(ReplaySession.T, _clipboard.pos, _clipboard.yaw, _clipboard.pitch, _clipboard.roll, _clipboard.fov);
            Toast($"Pose pasted at {Clock(ReplaySession.T)}");
        }

        private static void ToggleTake()
        {
            if (FreeCam.Take == null)
            {
                CameraPath.Follow = false;
                FreeCam.UseOriginal = false;
                FreeCam.Take = new List<CameraPath.Key>();
                ReplaySession.Paused = false;
                Toast($"Recording a take at {ReplaySession.Speed:0.##}x: fly the camera, N stops");
                return;
            }
            List<CameraPath.Key> take = FreeCam.Take;
            FreeCam.Take = null;
            int kept = CameraPath.AddTake(take);
            _picked.Clear();
            Toast(kept > 0 ? $"Take saved as {kept} keys. P plays it, and up/down set its speed" : "Take too short");
        }

        private static Camera ViewCamera => GameCamera.instance ? GameCamera.instance.GetComponent<Camera>() : null;

        private static void ToggleLook() => Toast(FreeCam.ToggleLookAt(ViewCamera));

        private static void HideAimed()
        {
            ZNetView nv = FreeCam.AimedObject(ViewCamera);
            if (!nv)
            {
                Toast("Aim at a recorded object first (screen center)");
                return;
            }
            ZDOID id = nv.GetZDO().m_uid;
            CameraPath.Snapshot("hide object");
            ReplaySession.Hidden.Add(new RecId(id.UserID, id.ID));
            Toast($"Hid {Utils.GetPrefabName(nv.gameObject)}");
        }

        private static void StepFrame(int dir)
        {
            ReplaySession.Paused = true;
            ReplaySession.Seek(ReplaySession.T + dir * ReplaySession.PlaySpeed / Plugin.ExportFps.Value);
        }

        // A message that stays up until the user does something, plus a moment to read it.
        public static void Notify(string text)
        {
            Toast(text);
            _toastSticky = true;
        }

        private static void StartExport()
        {
            string msg = Exporter.Toggle();
            if (msg != null) Notify(msg);
        }

        private static void Screenshot() => Toast($"Screenshot saved: {System.IO.Path.GetFileName(Exporter.Screenshot())}");

        private static void UndoEdit()
        {
            _picked.Clear();
            string what = CameraPath.Undo();
            Toast(what != null ? $"Undid {what}" : "Nothing to undo");
        }

        private static void RedoEdit()
        {
            _picked.Clear();
            string what = CameraPath.Redo();
            Toast(what != null ? $"Redid {what}" : "Nothing to redo");
        }

        private static void ToggleAttach(FreeCam.AttachMode mode) =>
            Toast(FreeCam.ToggleAttach(mode, GameCamera.instance ? GameCamera.instance.GetComponent<Camera>() : null));

        // Behind and above a player, looking at them.
        private static void GoTo(Player pl)
        {
            CameraPath.Follow = false;
            FreeCam.UseOriginal = false;
            FreeCam.Attach = FreeCam.AttachMode.None;
            Transform t = pl.transform;
            Vector3 pos = t.position - t.forward * 4f + Vector3.up * 2.5f;
            Vector3 e = Quaternion.LookRotation(t.position + Vector3.up * 1.2f - pos).eulerAngles;
            FreeCam.SetPose(pos, e.y, Mathf.DeltaAngle(0f, e.x), 0f, FreeCam.Fov);
        }

        private static void TogglePicked(CameraPath.Key k)
        {
            if (!_picked.Remove(k)) _picked.Add(k);
        }

        // Double-click: go to the key's time and put the camera exactly on its pose
        // (following the path already does both; the freecam needs the pose set).
        private static void GoToKey(CameraPath.Key k)
        {
            ReplaySession.Seek(k.t);
            FreeCam.UseOriginal = false;
            CameraPath.KeyWorld(k, out Vector3 pos, out float yaw, out float pitch, out float roll);
            FreeCam.SetPose(pos, yaw, pitch, roll, k.fov);
        }

        // Puts the freecam exactly on a key or bookmark pose.
        private static void MoveCameraTo(CameraPath.Key k)
        {
            CameraPath.Follow = false;
            FreeCam.UseOriginal = false;
            FreeCam.SetPose(k.pos, k.yaw, k.pitch, k.roll, k.fov);
        }

        private static void AddKeyHere()
        {
            bool replaced = CameraPath.Nearest(ReplaySession.T, 0.05f) >= 0;
            CameraPath.AddWorldKey(ReplaySession.T, FreeCam.Pos, FreeCam.Yaw, FreeCam.Pitch, FreeCam.Roll, FreeCam.Fov);
            Toast($"Key {CameraPath.Nearest(ReplaySession.T, 0.05f) + 1} {(replaced ? "updated" : "added")} at {Clock(ReplaySession.T)}");
        }

        // Feedback: a short click and a message in the middle of the screen. The click ignores the
        // listener pause, so it's heard while the replay is paused.
        private static string _toast;
        private static float _toastUntil;
        private static AudioSource _click;

        private static bool _toastSticky;

        private static bool UserActed()
        {
            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;
            return (kb != null && kb.anyKey.isPressed) || (mouse != null && (mouse.leftButton.isPressed || mouse.rightButton.isPressed))
                || ZInput.GetMouseDelta().sqrMagnitude > 0f;
        }

        private static void Toast(string text)
        {
            _toastSticky = false;
            _toast = text;
            _toastUntil = Time.unscaledTime + 1.5f;
            if (!_click)
            {
                var go = new GameObject("ReplayModClick");
                Object.DontDestroyOnLoad(go);
                _click = go.AddComponent<AudioSource>();
                _click.ignoreListenerPause = true;
                _click.spatialBlend = 0f;
                _click.volume = 0.5f;
                // A dry UI sound: no cave or building reverb, no filters on the listener.
                _click.bypassEffects = _click.bypassListenerEffects = _click.bypassReverbZones = true;
                _click.reverbZoneMix = 0f;
                const int rate = 44100;
                var data = new float[rate / 12];
                for (int i = 0; i < data.Length; i++) data[i] = Mathf.Sin(2f * Mathf.PI * 1320f * i / rate) * Mathf.Exp(-i / (rate * 0.015f));
                _click.clip = AudioClip.Create("ReplayModClick", data.Length, 1, rate, false);
                // net48 can't bind Unity 6's ReadOnlySpan overload: pick the float[] one (see the modding guide).
                typeof(AudioClip).GetMethod("SetData", new[] { typeof(float[]), typeof(int) }).Invoke(_click.clip, new object[] { data, 0 });
            }
            _click.Play();
        }

        private static void DrawToast()
        {
            if (_toastSticky && UserActed())
            {
                _toastSticky = false;
                _toastUntil = Time.unscaledTime + 3f;
            }
            if (_toast == null || (!_toastSticky && Time.unscaledTime > _toastUntil)) return;
            Vector2 size = UiStyle.Big.CalcSize(new GUIContent(_toast));
            var r = new Rect((Screen.width - size.x) / 2f - 12f, Screen.height * 0.3f, size.x + 24f, size.y + 10f);
            UiStyle.Fill(r, UiStyle.Panel);
            GUI.Label(new Rect(r.x + 12f, r.y + 5f, size.x, size.y), _toast, UiStyle.Big);
        }

        private static void TogglePause()
        {
            if (ReplaySession.Paused && ReplaySession.T >= ReplaySession.Duration) ReplaySession.Seek(0f);
            ReplaySession.Paused = !ReplaySession.Paused;
        }

        // While on the path this sets the whole path's speed; its keys keep their speeds relative to each other.
        private static void StepSpeed(int dir)
        {
            bool onPath = ReplaySession.PathSpeed;
            float current = onPath ? CameraPath.Rate : ReplaySession.Speed;
            int i = 0;
            float best = float.MaxValue;
            for (int k = 0; k < Speeds.Length; k++)
            {
                float d = Mathf.Abs(Speeds[k] - current);
                if (d < best) { best = d; i = k; }
            }
            float next = Speeds[Mathf.Clamp(i + dir, 0, Speeds.Length - 1)];
            if (onPath) CameraPath.SetRate(next);
            else ReplaySession.Speed = next;
        }

        public static void OnGUI()
        {
            // The game's pause and settings menus are drawn below IMGUI: nothing of ours goes on top of them.
            if (!ReplaySession.Active || !ReplaySession.Ready || Exporter.HideUi || Menu.IsVisible()) return;
            Typing = CursorFree && GUIUtility.keyboardControl != 0;
            if (Event.current.type == EventType.MouseDown && !(CursorFree && _panel.Contains(Event.current.mousePosition))) GUIUtility.keyboardControl = 0;
            if (_label == null)
            {
                _label = UiStyle.Label;
                _panelW = Plugin.MenuWidth.Value;
                _panelH = Plugin.MenuHeight.Value;
            }
            DrawGrid();
            if (GameCamera.instance) CameraPath.DrawLabels(GameCamera.instance.GetComponent<Camera>());
            DrawToast();
            if (ReplaySession.Loading) DrawLoading();
            MouseOverPanel = false;
            if (ShowStatus) Timeline();
            if (!CursorFree) return;
            _panel = GUILayout.Window(0x4D554E, new Rect(_panel.x, _panel.y, _panelW, _panelH), Panel, "Replay Mod", UiStyle.Window,
                GUILayout.Width(_panelW), GUILayout.Height(_panelH));
            MouseOverPanel |= _panel.Contains(Event.current.mousePosition);
            SelectOnScreen();
        }

        private static Vector2 _screenFrom;

        // With the cursor free, on the game itself: a click on a key jumps to its time, a double-click to its view
        // too, Shift+click selects or deselects it, and dragging selects the keys in the box (Shift adds them). hotControl keeps the drag ours over the menu.
        private static void SelectOnScreen()
        {
            int id = GUIUtility.GetControlID("ReplayModScreenSelect".GetHashCode(), FocusType.Passive);
            Event e = Event.current;
            if (e.GetTypeForControl(id) == EventType.MouseDown && e.button == 0 && !MouseOverPanel)
            {
                GUIUtility.hotControl = id;
                _screenFrom = e.mousePosition;
                _clicks = e.clickCount;
                e.Use();
                return;
            }
            if (GUIUtility.hotControl != id) return;
            Rect box = Rect.MinMaxRect(Mathf.Min(_screenFrom.x, e.mousePosition.x), Mathf.Min(_screenFrom.y, e.mousePosition.y),
                Mathf.Max(_screenFrom.x, e.mousePosition.x), Mathf.Max(_screenFrom.y, e.mousePosition.y));
            bool dragged = Mathf.Max(box.width, box.height) >= KeyDragStart;
            if (e.type == EventType.Repaint && dragged) UiStyle.Fill(box, new Color(1f, 0.4f, 0.15f, 0.3f));
            if (e.GetTypeForControl(id) != EventType.MouseUp || e.button != 0) return;
            GUIUtility.hotControl = 0;
            e.Use();
            if (dragged)
            {
                if (!e.shift) _picked.Clear();
                _picked.UnionWith(CameraPath.KeysIn(box, ViewCamera));
                return;
            }
            CameraPath.Key k = CameraPath.KeyAt(_screenFrom, ViewCamera);
            if (k == null)
            {
                if (_clicks == 2 && !e.shift) _picked.Clear();
            }
            else if (e.shift) TogglePicked(k);
            else if (_clicks == 2) GoToKey(k);
            else ReplaySession.Seek(k.t);
        }

        private static GUIStyle _noWrap;

        // Over the loading screen while the destination of a far jump loads (see ReplaySession.Loading).
        private static void DrawLoading()
        {
            string text = $"Loading area after a far teleport ({ReplaySession.LoadingSeconds:0} s). The replay is paused.";
            if (_noWrap == null) _noWrap = new GUIStyle(_label) { wordWrap = false, clipping = TextClipping.Overflow };
            Vector2 size = _noWrap.CalcSize(new GUIContent(text));
            var box = new Rect((Screen.width - size.x) / 2f - 14f, Screen.height * 0.42f, size.x + 28f, size.y + 16f);
            GUI.Box(box, GUIContent.none);
            GUI.Label(new Rect(box.x + 14f, box.y + 8f, size.x + 4f, size.y), text, _noWrap);
        }

        // Timeline across the bottom. Click or drag on the track to seek (Tab frees the cursor).
        private static bool _dragging, _dragMoved, _selecting, _scrubbing;
        private static float _pressX;

        // Red and blinking for a moment when flying inputs arrive that the path or original camera is ignoring.
        private static string ViewText()
        {
            string text = (CameraPath.Follow ? "   ON PATH" : "") + (FreeCam.UseOriginal ? "   ORIGINAL CAMERA" : "");
            bool flash = Time.unscaledTime - FreeCam.IgnoredInputAt < 0.6f && Mathf.Repeat(Time.unscaledTime * 6f, 1f) < 0.5f;
            return flash && text.Length > 0 ? $"<color=#ff3030>{text}</color>" : text;
        }
        private static string LookText() => FreeCam.LookName != null ? $"   LOOKING AT {FreeCam.LookName}" : "";
        private static CameraPath.Key _dragKey;
        // A key moves only once the mouse has gone a few pixels, and keeps where it was grabbed: a click to select
        // it used to nudge it.
        private const float KeyDragStart = 5f;
        private static float _keyPressX, _keyGrab;
        // Dragging along the key row selects the keys in that stretch (Shift adds them).
        private static bool _boxing, _boxAdd;
        private static int _clicks; // 2 = the press that began this drag or click was a double-click's second
        private static float _boxFrom;
        private static float _lastDragSeek;
        // The part of the replay the timeline shows. The wheel zooms it; a length of 0 = the whole replay.
        private static float _viewFrom, _viewLen, _viewT;

        // Zooms so that the time under the mouse stays under it.
        private static void ZoomView(ref float from, ref float len, float at, float factor, float dur)
        {
            float next = Mathf.Clamp(len * factor, Mathf.Min(1f, dur), dur);
            from = Mathf.Clamp(at - (at - from) * next / len, 0f, dur - next);
            len = next;
        }

        private static void Timeline()
        {
            float dur = Mathf.Max(ReplaySession.Duration, 0.01f);
            float w = Screen.width - 32f;
            if (!CursorFree)
            {
                // Flying: a slim progress line, the state in large text and the keys below, on a dark backing.
                Rect thin = new Rect(16f, Screen.height - 10f, w, 4f);
                UiStyle.Fill(thin, UiStyle.Track);
                UiStyle.Fill(new Rect(thin.x, thin.y, thin.width * ReplaySession.T / dur, thin.height), UiStyle.Played);
                string state = $"{Clock(ReplaySession.T)} / {Clock(dur)}   {(ReplaySession.Paused ? "PAUSED   " : "")}{SpeedText()}   {KeyText()}" +
                    $"{ViewText()}{(FreeCam.Take != null ? "   RECORDING TAKE" : "")}" +
                    $"{(FreeCam.Attach != FreeCam.AttachMode.None ? $"   {FreeCam.ModeName(FreeCam.Attach).ToUpperInvariant()} {FreeCam.AttachName}" : "")}{LookText()}";
                const string keys = "Tab timeline/menu   Space play   ←/→ seek   ↑/↓ speed   K key   N take   J follow (Shift: mount)   B orbit   L look at   , . frame   F9 screenshot   F10 export   P follow path   [ ] prev/next key (Shift: first/last)   1-9 bookmark (Ctrl+ saves)   G guide (hold: hide/show)   T hide";
                Vector2 s1 = UiStyle.Big.CalcSize(new GUIContent(state)), s2 = UiStyle.Small.CalcSize(new GUIContent(keys));
                Rect back = new Rect(16f, Screen.height - 22f - s1.y - s2.y - 8f, Mathf.Max(s1.x, s2.x) + 20f, s1.y + s2.y + 8f);
                UiStyle.Fill(back, UiStyle.Panel);
                GUI.Label(new Rect(back.x + 10f, back.y + 4f, s1.x, s1.y), state, UiStyle.Big);
                GUI.Label(new Rect(back.x + 10f, back.y + 4f + s1.y, s2.x, s2.y), keys, UiStyle.Small);
                return;
            }

            Rect bar = new Rect(16f, Screen.height - 100f, w, 88f);
            UiStyle.Fill(bar, UiStyle.Panel);
            MouseOverPanel |= bar.Contains(Event.current.mousePosition);

            Rect row = new Rect(bar.x + 10f, bar.y + 8f, bar.width - 20f, 26f);
            if (GUI.Button(new Rect(row.x, row.y, 70f, 26f), ReplaySession.Paused ? "Play" : "Pause")) TogglePause();
            if (GUI.Button(new Rect(row.x + 76f, row.y, 34f, 26f), "-")) StepSpeed(-1);
            GUI.Label(new Rect(row.x + 114f, row.y + 3f, 46f, 22f), $"<b>{SpeedText()}</b>", _label);
            if (GUI.Button(new Rect(row.x + 160f, row.y, 34f, 26f), "+")) StepSpeed(1);
            GUI.Label(new Rect(row.x + 206f, row.y + 3f, 800f, 22f), $"<b>{Clock(ReplaySession.T)}</b> / {Clock(dur)}     <b>{KeyText()}{ViewText()}{LookText()}</b>", _label);

            // Far enough below the buttons that the camera keys above the track stay clear of them.
            Rect track = new Rect(bar.x + 10f, bar.y + 56f, bar.width - 20f, 22f);
            UiStyle.Fill(track, UiStyle.Track);
            Event e = Event.current;
            Vector2 mouse = e.mousePosition;
            float len = _viewLen > 0f ? Mathf.Min(_viewLen, dur) : dur, from = Mathf.Clamp(_viewFrom, 0f, dur - len);
            // The view holds still during a drag, which remembers where on the screen it began.
            bool still = _dragging || _boxing || _dragKey != null;
            if (e.type == EventType.ScrollWheel && bar.Contains(mouse) && !_panel.Contains(mouse))
            {
                float at = from + Mathf.Clamp01((mouse.x - track.x) / track.width) * len;
                if (!still && e.delta.y != 0f) ZoomView(ref from, ref len, at, e.delta.y < 0f ? 0.8f : 1.25f, dur);
                e.Use();
            }
            // Zoomed in, the view goes along with the playhead when it leaves, by a seek or by playing on.
            if (!still && ReplaySession.T != _viewT)
            {
                bool wasIn = _viewT >= from && _viewT <= from + len, isIn = ReplaySession.T >= from && ReplaySession.T <= from + len;
                if (!isIn && (wasIn || ReplaySession.Paused)) from = Mathf.Clamp(ReplaySession.T - len * 0.1f, 0f, dur - len);
                _viewT = ReplaySession.T;
            }
            _viewFrom = from;
            _viewLen = len < dur ? len : 0f;
            float XOf(float t) => track.x + track.width * (t - from) / len;
            float TimeAt(float x) => from + Mathf.Clamp01((x - track.x) / track.width) * len;
            bool InView(float t) => t >= from - len * 0.001f && t <= from + len * 1.001f;
            // From a to b, as far as it's in view.
            void FillSpan(float a, float b, float y, float height, Color c)
            {
                float left = Mathf.Max(XOf(a), track.x), right = Mathf.Min(XOf(b), track.xMax);
                if (right > left) UiStyle.Fill(new Rect(left, y, right - left, height), c);
            }

            float step = len > 600f ? 60f : len > 120f ? 10f : len > 20f ? 5f : len > 5f ? 1f : 0.1f;
            int perMajor = step >= 5f ? 6 : 10;
            for (int i = Mathf.Max(1, Mathf.CeilToInt(from / step)); i * step < from + len; i++)
            {
                bool major = i % perMajor == 0;
                UiStyle.Fill(new Rect(XOf(i * step), track.y + (major ? 0f : 12f), 1f, major ? track.height : 10f), UiStyle.Tick);
            }
            FillSpan(0f, ReplaySession.T, track.y + track.height - 4f, 4f, UiStyle.Played);
            float head = XOf(ReplaySession.T);
            if (InView(ReplaySession.T)) UiStyle.Fill(new Rect(head - 1.5f, track.y - 4f, 3f, track.height + 8f), Color.white);

            // The clip range, when part of the replay is marked for trimming.
            if (_clipIn > 0f || _clipOut > 0f) FillSpan(_clipIn, _clipOut > 0f ? _clipOut : dur, track.y, track.height, new Color(0.4f, 0.8f, 1f, 0.35f));

            // Auto-markers sit in the track as colored ticks; hovering one shows what happened.
            string tip = null;
            foreach (ReplayEvent mk in ReplaySession.Data.Markers)
            {
                if (!InView(mk.T)) continue;
                float x = XOf(mk.T);
                UiStyle.Fill(new Rect(x - 1.5f, track.y, 3f, track.height), MarkerColor((MarkerKind)(int)mk.F));
                if (new Rect(x - 4f, track.y, 8f, track.height).Contains(mouse)) tip = $"{Clock(mk.T)}  {mk.S}";
            }

            // Camera keys sit just above the track: click jumps to one, drag retimes it, right-click deletes it.
            int keyNo = 0;
            CameraPath.Key current = CurrentKey();
            foreach (CameraPath.Key k in CameraPath.Keys.ToArray())
            {
                keyNo++;
                if (!InView(k.t)) continue;
                Rect m = new Rect(XOf(k.t) - 6f, track.y - 16f, 12f, 12f);
                UiStyle.Fill(m, IsPicked(k) ? UiStyle.Picked : k == current ? Color.white : UiStyle.Played);
                if (m.Contains(mouse)) tip = $"Key {keyNo}  {Clock(k.t)}  {EaseName(k.ease)}  {k.speed:0.##}x  FOV {k.fov:0}  roll {k.roll:0}°";
                if (e.type == EventType.MouseDown && m.Contains(mouse))
                {
                    if (e.button == 1)
                    {
                        _picked.Remove(k);
                        CameraPath.RemoveNearest(k.t, 0.01f);
                    }
                    else if (e.shift) TogglePicked(k);
                    else if (e.clickCount == 2)
                    {
                        GoToKey(k);
                        _dragKey = null;
                    }
                    else
                    {
                        _dragKey = k;
                        _dragMoved = false;
                        _keyPressX = mouse.x;
                        _keyGrab = TimeAt(mouse.x) - k.t;
                    }
                    e.Use();
                }
            }
            if (_dragKey != null)
            {
                if (e.type == EventType.MouseDrag && !_dragMoved && Mathf.Abs(mouse.x - _keyPressX) < KeyDragStart) e.Use();
                else if (e.type == EventType.MouseDrag)
                {
                    if (!_dragMoved) CameraPath.Snapshot(_picked.Count > 1 ? $"move {_picked.Count} keys" : "move key");
                    float to = Mathf.Clamp(TimeAt(mouse.x) - _keyGrab, 0f, dur);
                    // Snaps to markers within a few pixels; Alt turns that off.
                    if (!e.alt)
                    {
                        foreach (ReplayEvent mk in ReplaySession.Data.Markers)
                        {
                            if (Mathf.Abs(track.width * (mk.T - to) / len) <= 6f) to = mk.T;
                        }
                    }
                    if (_picked.Contains(_dragKey))
                    {
                        // Moves as a group, stopping when one of them reaches an end of the replay.
                        float move = Mathf.Clamp(to - _dragKey.t, -_picked.Min(k => k.t), dur - _picked.Max(k => k.t));
                        foreach (CameraPath.Key k in _picked) k.t += move;
                    }
                    else _dragKey.t = to;
                    _dragMoved = true;
                    CameraPath.Resort();
                    GUI.Label(new Rect(mouse.x - 30f, track.y - 40f, 90f, 22f), Clock(_dragKey.t), _label);
                    e.Use();
                }
                else if (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp)
                {
                    if (_dragMoved) CameraPath.Changed();
                    else ReplaySession.Seek(_dragKey.t);
                    _dragKey = null;
                    e.Use();
                }
            }

            // The row the keys sit in: dragging across it selects the keys in that stretch.
            Rect keyRow = new Rect(track.x, track.y - 16f, track.width, 12f);
            if (e.type == EventType.MouseDown && e.button == 0 && _dragKey == null && keyRow.Contains(mouse))
            {
                _boxing = true;
                _boxAdd = e.shift;
                _clicks = e.clickCount;
                _boxFrom = mouse.x;
                e.Use();
            }
            else if (_boxing && e.type == EventType.MouseDrag) e.Use();
            else if (_boxing && (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp))
            {
                _boxing = false;
                float a = Mathf.Min(_boxFrom, mouse.x), b = Mathf.Max(_boxFrom, mouse.x);
                if (!_boxAdd && (b - a >= 3f || _clicks == 2)) _picked.Clear();
                if (b - a >= 3f)
                {
                    foreach (CameraPath.Key k in CameraPath.Keys)
                    {
                        float x = XOf(k.t);
                        if (InView(k.t) && x >= a - 6f && x <= b + 6f) _picked.Add(k);
                    }
                }
                e.Use();
            }
            if (_boxing)
            {
                float a = Mathf.Min(_boxFrom, mouse.x), b = Mathf.Max(_boxFrom, mouse.x);
                UiStyle.Fill(new Rect(a, keyRow.y - 2f, b - a, keyRow.height + 4f), new Color(1f, 0.4f, 0.15f, 0.3f));
            }

            Rect hit = new Rect(track.x, track.y - 2f, track.width, track.height + 8f);
            if (tip != null)
            {
                Vector2 size = UiStyle.Small.CalcSize(new GUIContent(tip));
                var r = new Rect(Mathf.Clamp(mouse.x - size.x / 2f, 8f, Screen.width - size.x - 16f), bar.y - size.y - 12f, size.x + 12f, size.y + 6f);
                UiStyle.Fill(r, UiStyle.Panel);
                GUI.Label(new Rect(r.x + 6f, r.y + 3f, size.x, size.y), tip, UiStyle.Small);
            }
            else if (hit.Contains(mouse))
            {
                GUI.Label(new Rect(mouse.x - 30f, track.y - 26f, 90f, 22f), Clock(TimeAt(mouse.x)), _label);
            }
            // A click seeks. Dragging selects a section for Trim, except from the playhead, which scrubs.
            if (e.type == EventType.MouseDown && e.button == 1 && hit.Contains(mouse))
            {
                _clipIn = _clipOut = 0f;
                e.Use();
            }
            else if (e.type == EventType.MouseDown && e.button == 0 && hit.Contains(mouse))
            {
                _dragging = true;
                _selecting = false;
                _scrubbing = Mathf.Abs(mouse.x - head) <= 10f;
                _pressX = mouse.x;
                e.Use();
            }
            else if (_dragging && e.type == EventType.MouseDrag)
            {
                if (_scrubbing) SeekTo(TimeAt(mouse.x), force: false);
                else if (_selecting || Mathf.Abs(mouse.x - _pressX) > 4f)
                {
                    _selecting = true;
                    float a = TimeAt(_pressX), b = TimeAt(mouse.x);
                    _clipIn = Mathf.Min(a, b);
                    _clipOut = Mathf.Max(a, b);
                }
                e.Use();
            }
            else if (_dragging && (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp))
            {
                _dragging = false;
                if (!_selecting) SeekTo(TimeAt(mouse.x), force: true);
                else if (_clipOut - _clipIn < 0.1f) _clipIn = _clipOut = 0f;
                e.Use();
            }
        }

        private static Color MarkerColor(MarkerKind k)
        {
            switch (k)
            {
                case MarkerKind.Death: return new Color(0.9f, 0.25f, 0.25f);
                case MarkerKind.Kill: return new Color(1f, 0.6f, 0.15f);
                case MarkerKind.Boss: return new Color(0.75f, 0.4f, 1f);
                case MarkerKind.Portal: return new Color(0.3f, 0.85f, 1f);
                case MarkerKind.Manual: return new Color(1f, 0.9f, 0.3f);
                default: return new Color(0.4f, 0.9f, 0.4f);
            }
        }

        private static void SeekTo(float t, bool force)
        {
            // Seeking rebuilds every object, so while dragging do it at most ~15 times a second.
            if (!force && Time.unscaledTime - _lastDragSeek < 0.066f) return;
            _lastDragSeek = Time.unscaledTime;
            ReplaySession.Seek(t);
        }

        // Drag the bottom-right corner of the menu to resize it. Runs first inside the window, so neither
        // the scroll view nor the window drag takes the click; hotControl keeps the drag ours outside the window.
        private const float Grip = 22f;

        private static void ResizeGrip()
        {
            int id = GUIUtility.GetControlID(FocusType.Passive);
            Event e = Event.current;
            var grip = new Rect(_panelW - Grip, _panelH - Grip, Grip, Grip);
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && grip.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        // Window-local mouse position = the new size.
                        _panelW = Mathf.Clamp(e.mousePosition.x + Grip / 2f, 280f, Screen.width - _panel.x);
                        _panelH = Mathf.Clamp(e.mousePosition.y + Grip / 2f, 200f, Screen.height - _panel.y);
                        e.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        Plugin.MenuWidth.Value = _panelW; // saved to the config file
                        Plugin.MenuHeight.Value = _panelH;
                        e.Use();
                    }
                    break;
            }
        }

        private static void Panel(int id)
        {
            // Highlighted search words are rich text. The skin is shared with other mods, so it goes back after.
            bool labelRich = GUI.skin.label.richText, buttonRich = GUI.skin.button.richText, toggleRich = GUI.skin.toggle.richText;
            GUI.skin.label.richText = GUI.skin.button.richText = GUI.skin.toggle.richText = true;
            PanelContents();
            GUI.skin.label.richText = labelRich;
            GUI.skin.button.richText = buttonRich;
            GUI.skin.toggle.richText = toggleRich;
        }

        // GUILayout controls whose text shows the search words highlighted.
        private static class Ui
        {
            public static void Label(string text, params GUILayoutOption[] o) => GUILayout.Label(Shown(text), o);
            public static void Label(string text, GUIStyle style, params GUILayoutOption[] o) => GUILayout.Label(Shown(text), style, o);
            public static bool Button(string text, params GUILayoutOption[] o) => GUILayout.Button(Shown(text), o);
            public static bool Button(string text, GUIStyle style, params GUILayoutOption[] o) => GUILayout.Button(Shown(text), style, o);
            public static bool Toggle(bool on, string text, params GUILayoutOption[] o) => GUILayout.Toggle(on, Shown(text), o);
            public static bool Toggle(bool on, string text, GUIStyle style, params GUILayoutOption[] o) => GUILayout.Toggle(on, Shown(text), style, o);
            public static bool RepeatButton(string text, params GUILayoutOption[] o) => GUILayout.RepeatButton(Shown(text), o);

            // Collects the text for the search, in the layout pass, then highlights the search words.
            private static string Shown(string text)
            {
                if (_collecting != null && Event.current.type == EventType.Layout) _collecting.Append(' ').Append(text);
                return Highlight(text, _search);
            }
        }

        // Colors each searched word in the text, leaving rich text tags as they are.
        internal static string Highlight(string text, string search)
        {
            if (string.IsNullOrEmpty(search)) return text;
            string[] words = search.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return text;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < text.Length;)
            {
                if (text[i] == '<')
                {
                    int close = text.IndexOf('>', i);
                    if (close > i)
                    {
                        sb.Append(text, i, close - i + 1);
                        i = close + 1;
                        continue;
                    }
                }
                int length = 0;
                foreach (string w in words)
                {
                    if (w.Length > length && string.Compare(text, i, w, 0, w.Length, System.StringComparison.OrdinalIgnoreCase) == 0 && text.IndexOf('<', i, w.Length) < 0) length = w.Length;
                }
                if (length == 0)
                {
                    sb.Append(text[i++]);
                    continue;
                }
                sb.Append("<color=#ffd040>").Append(text, i, length).Append("</color>");
                i += length;
            }
            return sb.ToString();
        }

        public static void SelfCheck()
        {
            if (Highlight("Hide the <b>roll</b> Roller", "ROLL") != "Hide the <b><color=#ffd040>roll</color></b> <color=#ffd040>Roll</color>er"
                || Highlight("<b>b</b>", "b") != "<b><color=#ffd040>b</color></b>" || Highlight("x", "") != "x")
            {
                Plugin.Log.LogError("search highlight self-check FAILED");
            }
            // Timeline zoom: the time under the mouse stays put, and the view stays inside the replay.
            float from = 0f, len = 100f;
            ZoomView(ref from, ref len, 75f, 0.5f, 100f);
            bool ok = Mathf.Abs(from - 37.5f) < 1e-3f && Mathf.Abs(len - 50f) < 1e-3f;
            for (int i = 0; i < 40; i++) ZoomView(ref from, ref len, 75f, 0.8f, 100f);
            ok &= len == 1f && from <= 75f && from + len >= 75f;
            for (int i = 0; i < 40; i++) ZoomView(ref from, ref len, 75f, 1.25f, 100f);
            ok &= len == 100f && from == 0f;
            if (!ok) Plugin.Log.LogError("timeline zoom self-check FAILED");
        }

        private static void PanelContents()
        {
            Event ev = Event.current;
            // Opening a section changes the layout, so that waits for the start of the next layout pass.
            if (ev.type == EventType.Layout && _foldToggle != null)
            {
                if (!_closed.Remove(_foldToggle)) _closed.Add(_foldToggle);
                _foldToggle = null;
                Plugin.ClosedSections.Value = string.Join("|", _closed);
            }
            // So does a change of search text.
            if (ev.type == EventType.Layout && _searchNext != null)
            {
                _search = _searchNext;
                _searchNext = null;
            }
            // Clicking elsewhere, Tab or Escape leaves a text field.
            if (ev.type == EventType.MouseDown || (ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Tab || ev.keyCode == KeyCode.Escape))) GUIUtility.keyboardControl = 0;
            ResizeGrip();

            GUILayout.BeginHorizontal();
            Ui.Label("Search:", GUILayout.ExpandWidth(false));
            string typed = GUILayout.TextField(_search);
            if (typed != _search) _searchNext = typed;
            if (Ui.Button("x", GUILayout.Width(24)))
            {
                _searchNext = "";
                GUIUtility.keyboardControl = 0;
            }
            GUILayout.EndHorizontal();

            _scroll = GUILayout.BeginScrollView(_scroll);

            Ui.Label($"{System.IO.Path.GetFileNameWithoutExtension(ReplaySession.Data.Path)}");
            Ui.Label($"World '{ReplaySession.Data.Header.WorldName}', recorded by {ReplaySession.Data.Header.PlayerName}");

            _searchHit = false;
            foreach (var s in Sections)
            {
                if (!Fold(s.title, s.keywords)) continue;
                _collecting = ev.type == EventType.Layout ? Collector(s.title) : null;
                s.draw();
                _collecting = null;
            }
            if (_search.Length > 0 && !_searchHit) Ui.Label("Nothing matches.");
            // A section that hasn't been open yet is drawn once out of sight, one per frame, so the search knows
            // its words too. Chosen in the layout pass, so every event of this frame draws the same one.
            if (ev.type == EventType.Layout) _harvest = System.Array.FindIndex(Sections, s => !_sectionText.ContainsKey(s.title));
            if (_harvest >= 0)
            {
                var s = Sections[_harvest];
                GUILayout.BeginArea(new Rect(-20000f, 0f, _panelW, 4000f));
                _collecting = ev.type == EventType.Layout ? Collector(s.title) : null;
                s.draw();
                _collecting = null;
                GUILayout.EndArea();
            }

            GUILayout.EndScrollView();
            GUI.Label(new Rect(_panelW - Grip, _panelH - Grip, Grip, Grip), "<b>//</b>", _label);
            if (ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter)) GUIUtility.keyboardControl = 0;
            GUI.DragWindow();
        }

        // The menu's sections: title, extra search words, and what's in them.
        private static readonly (string title, string keywords, System.Action draw)[] Sections =
        {
            ("Playback", "play pause restart seek frame step speed slow motion", PlaybackSection),
            ("Camera path", "key keys keyframe add delete copy paste undo redo clear previous next take record follow show line colour color ease speed time of day weather match original fov roll select move attach anchor rides", PathSection),
            ("Camera target", "follow mount orbit detach look at aim attach softness lag projectile arrow bolt spear bomb spell meteor missile", TargetSection),
            ("Camera controls", "original fov zoom roll pan move speed smoothing aim sensitivity yaw pitch invert lock height axis", ControlsSection),
            ("Framing", "guide grid thirds golden center safe wide vertical horizon", FramingSection),
            ("Picture", "exposure brightness temperature colour color saturation contrast bloom lens dirt sun shafts look grading revert depth of field dof focus blur aperture", PictureSection),
            ("Time and weather", "time of day clock sun night weather rain wind environment lines dust particles lod level of detail far distance", EnvironmentSection),
            ("Camera presets", "preset save load rename name", PresetsSection),
            ("Players", "player go to follow eyes first person pov", PlayersSection),
            ("Hide from the shot", "hide hidden show object players held items weapons projectiles arrows", HideSection),
            ("HUD and characters", "hud health bars damage numbers timeline status pose 50 hz motion", HudSection),
            ("Trim", "cut clip shorter trim start end save", TrimSection),
            ("Export", "video mp4 mov ffmpeg render frame rate fps size resolution sound audio screenshot folder explorer flash light brightness exposure codec h264 h265 hevc av1 prores bitrate kbps", ExportSection),
            ("Info", "objects rpc exit leave quit save without saving", InfoSection),
        };
        // The text of each section's controls, from when it was last drawn.
        private static readonly Dictionary<string, System.Text.StringBuilder> _sectionText = new Dictionary<string, System.Text.StringBuilder>();
        private static System.Text.StringBuilder _collecting;
        private static int _harvest = -1;

        private static System.Text.StringBuilder Collector(string title)
        {
            if (!_sectionText.TryGetValue(title, out var sb)) _sectionText[title] = sb = new System.Text.StringBuilder();
            return sb.Clear();
        }

        private static HashSet<string> _closed;
        private static string _foldToggle;
        private static GUIStyle _foldStyle;

        private static string _search = "", _searchNext;
        private static bool _searchHit;

        // Every word typed must appear in the section's title or keywords. Matching sections show open.
        private static bool SearchMatches(string text)
        {
            foreach (string word in _search.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                if (text.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            return true;
        }

        private static bool Fold(string title, string keywords)
        {
            if (_search.Length > 0)
            {
                if (!SearchMatches(title + " " + keywords + (_sectionText.TryGetValue(title, out var text) ? text.ToString() : ""))) return false;
                _searchHit = true;
                GUILayout.Space(4);
                Ui.Label($"<b>{title}</b>", _label);
                return true;
            }
            if (_closed == null) _closed = new HashSet<string>(Plugin.ClosedSections.Value.Split(new[] { '|' }, System.StringSplitOptions.RemoveEmptyEntries));
            if (_foldStyle == null) _foldStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold, richText = true };
            bool open = !_closed.Contains(title);
            GUILayout.Space(4);
            if (Ui.Button($"{(open ? "-" : "+")}  {title}", _foldStyle)) _foldToggle = title;
            return open;
        }

        private static void PlaybackSection()
        {
            GUILayout.BeginHorizontal();
            if (Ui.Button(ReplaySession.Paused ? "Play" : "Pause")) TogglePause();
            if (Ui.Button("Restart")) _queued = () => ReplaySession.Seek(0f);
            HeldButton("-5 s", () => ReplaySession.Seek(ReplaySession.T - 5f));
            HeldButton("+5 s", () => ReplaySession.Seek(ReplaySession.T + 5f));
            HeldButton("< Frame (,)", () => StepFrame(-1), 0.05f);
            HeldButton("Frame (.) >", () => StepFrame(1), 0.05f);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            foreach (float s in Speeds)
            {
                bool on = Mathf.Approximately(s, ReplaySession.Speed);
                if (Ui.Toggle(on, $"{s:0.##}x", GUI.skin.button) && !on) ReplaySession.Speed = s;
            }
            GUILayout.EndHorizontal();
        }

        private static bool _keySliding;
        private static Vector2 _keyWeatherScroll;

        private static List<string> Weathers()
        {
            if (_weathers == null && EnvMan.instance) _weathers = EnvMan.instance.m_environments.Select(e => e.m_name).Distinct().OrderBy(n => n).ToList();
            return _weathers ?? new List<string>();
        }

        // A number typed into a field: Enter applies it, leaving the field any other way forgets it.
        // The change waits for the next Update, because it can change this event's layout.
        private static string _editName, _editText;

        private static void NumberField(string label, float value, System.Action<float> commit)
        {
            string name = "ReplayModNumber" + label;
            Ui.Label(label, GUILayout.ExpandWidth(false));
            GUI.SetNextControlName(name);
            bool focused = GUI.GetNameOfFocusedControl() == name;
            if (!focused && _editName == name) _editName = null;
            string shown = _editName == name ? _editText : value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            Event e = Event.current;
            bool enter = focused && e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            string typed = GUILayout.TextField(shown, GUILayout.Width(62));
            if (typed != shown)
            {
                _editName = name;
                _editText = typed;
            }
            if (enter && _editName == name)
            {
                if (float.TryParse(_editText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) _queued = () => commit(v);
                _editName = null;
                GUIUtility.keyboardControl = 0;
                e.Use();
            }
        }

        private static void AttachPath(bool turn)
        {
            ZNetView nv = FreeCam.TargetOrAimed(ViewCamera);
            if (!nv)
            {
                Toast("Aim at a recorded object first (screen center)");
                return;
            }
            ZDOID id = nv.GetZDO().m_uid;
            string name = FreeCam.NameOf(nv);
            CameraPath.SetAnchor(new CameraPath.PathAnchor { Target = new RecId(id.UserID, id.ID), Turn = turn, Name = name });
            Toast($"Path now {(turn ? "moves and turns" : "moves")} with {name}");
        }

        private static void PathSection()
        {
            Ui.Label($"{CameraPath.Keys.Count} keys. Fly to a pose, move the timeline, press K. K on a key's time re-poses it; drag keys on the timeline to retime them.");
            GUILayout.BeginHorizontal();
            if (Ui.Button("Add key (K)")) AddKeyHere();
            if (Ui.Button("Delete (Del)")) DeleteKeys();
            if (Ui.Button("Copy (Ctrl+C)")) CopyKey();
            if (Ui.Button("Paste (Ctrl+V)")) PasteKey();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUI.enabled = CameraPath.CanUndo;
            if (Ui.Button("Undo (Ctrl+Z)")) UndoEdit();
            GUI.enabled = CameraPath.CanRedo;
            if (Ui.Button("Redo (Ctrl+Y)")) RedoEdit();
            GUI.enabled = true;
            if (Ui.Button("Clear all") && CameraPath.Keys.Count > 0) _confirmClear = true;
            GUILayout.EndHorizontal();
            if (_confirmClear)
            {
                GUILayout.BeginHorizontal();
                Ui.Label($"Delete all {CameraPath.Keys.Count} keys?");
                if (Ui.Button("Yes")) { CameraPath.Clear(); _confirmClear = false; }
                if (Ui.Button("No")) _confirmClear = false;
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            HeldButton("< Prev key ([)", () => ReplaySession.Seek(CameraPath.Neighbor(ReplaySession.T, -1)), 0.2f);
            HeldButton("Next key (]) >", () => ReplaySession.Seek(CameraPath.Neighbor(ReplaySession.T, 1)), 0.2f);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Ui.Button("Select all keys"))
            {
                _picked.Clear();
                _picked.UnionWith(CameraPath.Keys);
            }
            if (Ui.Button($"Select none ({_picked.Count})")) _picked.Clear();
            GUILayout.EndHorizontal();
            Ui.Label("Shift+click keys on the timeline, or drag along the row they sit in, to select them, or drag a box around them in the world: they drag and delete together. Shift+click again deselects one, a double-click on an empty spot all. In the world, clicking a key or its number works as on the timeline: click to jump to it, double-click for its view. Dragging snaps to markers (Alt: no snap). The wheel zooms the timeline.");
            Ui.Label($"Move the selected keys ({_picked.Count}) in the world, as seen from the camera:");
            GUI.enabled = _picked.Count > 0;
            GUILayout.BeginHorizontal();
            HeldButton("Left", () => MovePicked(Vector3.left));
            HeldButton("Right", () => MovePicked(Vector3.right));
            HeldButton("Up", () => MovePicked(Vector3.up));
            HeldButton("Down", () => MovePicked(Vector3.down));
            HeldButton("Forward", () => MovePicked(Vector3.forward));
            HeldButton("Back", () => MovePicked(Vector3.back));
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            GUILayout.BeginHorizontal();
            Ui.Label("Each step:");
            foreach (float s in MoveSteps)
            {
                if (Ui.Toggle(_moveStep == s, $"{s:0.#} m", GUI.skin.button)) _moveStep = s;
            }
            GUILayout.EndHorizontal();
            if (Ui.Button(FreeCam.Take != null ? "Stop take (N)" : $"Record a take at {ReplaySession.Speed:0.##}x: fly by hand, saved as keys (N)")) ToggleTake();
            Ui.Label("Whole path speed, times each key's speed (up/down while following):");
            GUILayout.BeginHorizontal();
            foreach (float s in Speeds)
            {
                bool on = Mathf.Approximately(s, CameraPath.Rate);
                if (Ui.Toggle(on, $"{s:0.##}x", GUI.skin.button) && !on) CameraPath.SetRate(s);
            }
            GUILayout.EndHorizontal();
            if (CameraPath.Anchor != null)
            {
                if (Ui.Button($"Path {(CameraPath.Anchor.Turn ? "moves and turns" : "moves")} with {CameraPath.Anchor.Name}. Click to fix it in the world")) _queued = () => CameraPath.SetAnchor(null);
            }
            else
            {
                GUILayout.BeginHorizontal();
                if (Ui.Button("Path moves with target")) _queued = () => AttachPath(false);
                if (Ui.Button("Moves and turns with it")) _queued = () => AttachPath(true);
                GUILayout.EndHorizontal();
            }
            CameraPath.Follow = Ui.Toggle(CameraPath.Follow, "Follow path (P)");
            CameraPath.Show = Ui.Toggle(CameraPath.Show, CameraPath.Keys.Count >= 2
                ? $"Show path (V): green slow, red fast, fastest {CameraPath.FastestSpeed:0.#} m/s"
                : "Show path (V, hidden while following)");

            int seg = CameraPath.SegmentAt(ReplaySession.T);
            if (seg < 0) return;
            CameraPath.Key at = CameraPath.Keys[seg];
            Ui.Label($"<b>Key {seg + 1}</b> at {Clock(at.t)}", _label);
            GUILayout.BeginHorizontal();
            NumberField("Time", at.t, v =>
            {
                CameraPath.Snapshot("edit key");
                at.t = Mathf.Clamp(v, 0f, ReplaySession.Duration);
                CameraPath.Changed();
                ReplaySession.Seek(at.t); // stay on this key
            });
            NumberField("FOV", at.fov, v =>
            {
                CameraPath.Snapshot("edit key");
                at.fov = Mathf.Clamp(v, 5f, 140f);
                CameraPath.Changed();
            });
            NumberField("Roll", -at.roll, v =>
            {
                CameraPath.Snapshot("edit key");
                at.roll = -v;
                CameraPath.Changed();
            });
            GUILayout.EndHorizontal();
            float fov = Slider("FOV", at.fov, 5f, 140f, "0", 65f);
            float roll = -Slider("Roll", -at.roll, -180f, 180f, "0", 0f);
            // Time of day: blends to the next key that sets it. Weather: changes at the key and stays.
            bool setsDay = at.day >= 0f;
            if (Ui.Toggle(setsDay, "Set the time of day at this key") != setsDay)
            {
                _queued = () =>
                {
                    CameraPath.Snapshot("key time of day");
                    at.day = setsDay || !EnvMan.instance ? -1f : EnvMan.instance.GetDayFraction();
                    CameraPath.Changed();
                };
            }
            float day = setsDay ? Slider($"Time {DayClock(at.day)}", at.day, 0f, 0.999f, "0.000", 0.5f) : at.day;
            if (setsDay && Ui.Button("Match original time")) _queued = () => MatchOriginal(at, true);
            if (fov != at.fov || roll != at.roll || day != at.day)
            {
                if (!_keySliding) CameraPath.Snapshot("edit key");
                _keySliding = true;
                at.fov = fov;
                at.roll = roll;
                at.day = day;
                CameraPath.Resort();
            }
            bool setsWeather = at.weather.Length > 0;
            if (Ui.Toggle(setsWeather, "Change the weather at this key") != setsWeather)
            {
                _queued = () =>
                {
                    CameraPath.Snapshot("key weather");
                    at.weather = setsWeather || !EnvMan.instance ? "" : EnvMan.instance.GetCurrentEnvironment()?.m_name ?? "";
                    CameraPath.Changed();
                };
            }
            if (setsWeather)
            {
                if (Ui.Button("Match original weather")) _queued = () => MatchOriginal(at, false);
                _keyWeatherScroll = GUILayout.BeginScrollView(_keyWeatherScroll, GUILayout.Height(110));
                foreach (string w in Weathers())
                {
                    if (Ui.Toggle(at.weather == w, w, GUI.skin.button) && at.weather != w)
                    {
                        CameraPath.Snapshot("key weather");
                        at.weather = w;
                        CameraPath.Changed();
                    }
                }
                GUILayout.EndScrollView();
            }
            if (_keySliding && GUIUtility.hotControl == 0)
            {
                _keySliding = false;
                CameraPath.Changed();
            }
            // Speed track: the replay speed at this key while following the path. The camera keeps
            // its pace, so slow motion doesn't slow the camera move.
            // With this key among several selected ones, a speed goes to all of them.
            bool many = _picked.Count > 1 && _picked.Contains(at);
            Ui.Label(many ? $"Replay speed while following, {_picked.Count} selected keys: {at.speed:0.##}x"
                : $"Replay speed here while following: {at.speed:0.##}x");
            if (CameraPath.Rate != 1f) Ui.Label($"With the whole path at {CameraPath.Rate:0.##}x, this plays at {at.speed * CameraPath.Rate:0.##}x.");
            GUILayout.BeginHorizontal();
            foreach (float sp in Speeds)
            {
                bool on = many ? _picked.All(k => Mathf.Approximately(k.speed, sp)) : Mathf.Approximately(at.speed, sp);
                if (Ui.Toggle(on, $"{sp:0.##}x", GUI.skin.button) && !on)
                {
                    CameraPath.Snapshot(many ? $"change speed of {_picked.Count} keys" : "change key speed");
                    if (many) foreach (CameraPath.Key k in _picked) k.speed = sp;
                    else at.speed = sp;
                    CameraPath.Changed();
                }
            }
            GUILayout.EndHorizontal();
            if (seg >= CameraPath.Keys.Count - 1) return;
            Ui.Label($"Move to key {seg + 2}:");
            GUILayout.BeginHorizontal();
            foreach (CameraPath.Ease ease in System.Enum.GetValues(typeof(CameraPath.Ease)))
            {
                if (Ui.Toggle(at.ease == ease, EaseName(ease), GUI.skin.button) && at.ease != ease)
                {
                    CameraPath.Snapshot("change ease");
                    at.ease = ease;
                    CameraPath.Changed();
                }
            }
            GUILayout.EndHorizontal();
        }

        // The key takes what the recording had at the key's time.
        private static void MatchOriginal(CameraPath.Key k, bool day)
        {
            ReplayEvent rec = ReplaySession.SampleEnv(k.t);
            if (rec == null)
            {
                Toast("This recording has no time or weather saved");
                return;
            }
            CameraPath.Snapshot(day ? "key time of day" : "key weather");
            if (day) k.day = rec.F;
            else k.weather = rec.S;
            CameraPath.Changed();
        }

        private static void TargetSection()
        {
            Ui.Label(FreeCam.Attach == FreeCam.AttachMode.None
                ? "Aim the screen center at a character, vehicle or projectile (pause first to catch a fast one)."
                : $"{FreeCam.ModeName(FreeCam.Attach)} {FreeCam.AttachName}. Fly to change the offset.");
            GUILayout.BeginHorizontal();
            if (FreeCam.Attach == FreeCam.AttachMode.None)
            {
                if (Ui.Button("Follow (J)")) ToggleAttach(FreeCam.AttachMode.Follow);
                if (Ui.Button("Mount (Shift+J)")) ToggleAttach(FreeCam.AttachMode.Mount);
                if (Ui.Button("Orbit (B)")) ToggleAttach(FreeCam.AttachMode.Orbit);
            }
            else if (Ui.Button("Detach (J)")) ToggleAttach(FreeCam.AttachMode.None);
            GUILayout.EndHorizontal();
            if (Ui.Button(FreeCam.LookName != null ? $"Stop looking at {FreeCam.LookName} (L)" : "Look at aimed object (L)")) ToggleLook();
            FreeCam.LookSmoothing = Slider("Look softness (s)", FreeCam.LookSmoothing, 0f, 2f, "0.00", 0.25f);
            FreeCam.FollowLag = Slider("Follow softness (s)", FreeCam.FollowLag, 0f, 2f, "0.00", 0f);
            FreeCam.OrbitSpeed = Slider("Orbit speed (°/s)", FreeCam.OrbitSpeed, -90f, 90f, "0", 20f);
        }

        private static void HideSection()
        {
            GUILayout.BeginHorizontal();
            if (Ui.Button("Hide aimed object (U)")) HideAimed();
            GUI.enabled = ReplaySession.Hidden.Count > 0;
            if (Ui.Button($"Show hidden ({ReplaySession.Hidden.Count})"))
            {
                CameraPath.Snapshot("show hidden");
                ReplaySession.ShowAllHidden();
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            ReplaySession.HidePlayers = Ui.Toggle(ReplaySession.HidePlayers, "Hide all players");
            ReplaySession.HideHeld = Ui.Toggle(ReplaySession.HideHeld, "Hide what players hold");
            ReplaySession.HideProjectiles = Ui.Toggle(ReplaySession.HideProjectiles, "Hide projectiles (arrows, spells, thrown things)");
        }

        private static void PictureSection()
        {
            Picture.Brightness = Slider("Brightness", Picture.Brightness, -0.5f, 0.5f, "0.00", 0f);
            Picture.Exposure = Slider("Exposure", Picture.Exposure, -3f, 3f, "0.00", 0f);
            Picture.Temperature = Slider("Temperature", Picture.Temperature, -100f, 100f, "0", 0f);
            Picture.Saturation = Slider("Saturation", Picture.Saturation, 0f, 2f, "0.00", 1f);
            Picture.Contrast = Slider("Contrast", Picture.Contrast, 0.5f, 2f, "0.00", 1f);
            Picture.Bloom = Slider("Bloom", Picture.Bloom, 0f, 3f, "0.00", 1f);
            Picture.LensDirt = Ui.Toggle(Picture.LensDirt, "Lens dirt in the bloom");
            Picture.Shafts = Slider("Sun shafts", Picture.Shafts, 0f, 3f, "0.00", 1f);
            if (Ui.Button("Revert all")) Picture.ResetValues();
            FreeCam.DofOn = Ui.Toggle(FreeCam.DofOn, "Depth of field");
            if (!FreeCam.DofOn) return;
            FreeCam.DofAuto = Ui.Toggle(FreeCam.DofAuto, "Auto focus (look-at target, or the screen center)");
            if (FreeCam.DofAuto) Ui.Label($"Focus: {FreeCam.DofDistance:0.0} m");
            else FreeCam.DofDistance = Slider("Focus (m)", FreeCam.DofDistance, 0.5f, 200f, "0.0", 10f);
            FreeCam.DofAperture = Slider("Blur", FreeCam.DofAperture, 0.05f, FreeCam.DofMaxAperture, "0.00", 0.5f);
        }

        // Part of the replay to save as its own shorter replay.
        private static float _clipIn, _clipOut;

        // The section selected on the timeline (the one Trim saves), if any.
        public static bool Selection(out float start, out float end)
        {
            start = _clipIn;
            end = _clipOut > 0f ? _clipOut : ReplaySession.Duration;
            return _clipIn > 0f || _clipOut > 0f;
        }

        public static void NewReplay()
        {
            _clipIn = _clipOut = 0f;
            _viewFrom = _viewLen = 0f;
            _picked.Clear();
        }

        private static void TrimSection()
        {
            float end = _clipOut > 0f ? _clipOut : ReplaySession.Duration;
            Ui.Label($"From {Clock(_clipIn)} to {Clock(end)} ({end - _clipIn:0.0} s). Camera keys in that part go with it.");
            Ui.Label("Drag along the timeline to select a section; right-click it to clear.");
            GUILayout.BeginHorizontal();
            if (Ui.Button("Start at playhead")) _clipIn = Mathf.Min(ReplaySession.T, end - 0.1f);
            if (Ui.Button("End at playhead")) _clipOut = Mathf.Max(ReplaySession.T, _clipIn + 0.1f);
            if (Ui.Button("Whole replay")) _clipIn = _clipOut = 0f;
            GUILayout.EndHorizontal();
            GUI.enabled = !Clipper.Busy;
            if (Ui.Button(Clipper.Busy ? "Saving..." : "Save as a new replay"))
            {
                string source = ReplaySession.Data.Path;
                string dest = Clipper.FreeName(System.IO.Path.GetFileNameWithoutExtension(source));
                Clipper.Start(new[] { source }, _clipIn, end, dest, CameraPath.ClipText(_clipIn, end), false);
                Toast("Saving the clip...");
            }
            GUI.enabled = true;
        }

        private static void ControlsSection()
        {
            FreeCam.UseOriginal = Ui.Toggle(FreeCam.UseOriginal, "Original camera (what the recorder saw) (O)");
            FreeCam.Fov = Slider("FOV", FreeCam.Fov, 5f, 140f, "0", 65f);
            FreeCam.Roll = -Slider("Roll", -FreeCam.Roll, -180f, 180f, "0", 0f); // right on the slider = roll right
            FreeCam.MoveSpeed = Slider("Pan speed (m/s)", FreeCam.MoveSpeed, 0.2f, 200f, "0.0", 8f);
            FreeCam.Smoothing = Slider("Pan smoothing", FreeCam.Smoothing, 0f, 1f, "0.00", 0.3f);
            FreeCam.AimSmoothing = Slider("Aim smoothing", FreeCam.AimSmoothing, 0f, 1f, "0.00", 0f);
            FreeCam.SensYaw = Slider("Yaw sensitivity", FreeCam.SensYaw, 0.05f, 4f, "0.00", 1f);
            FreeCam.SensPitch = Slider("Pitch sensitivity", FreeCam.SensPitch, 0.05f, 4f, "0.00", 1f);
            FreeCam.RollSpeed = Slider("Roll speed (°/s, Z/C)", FreeCam.RollSpeed, 2f, 180f, "0", 45f);
            FreeCam.InvertY = Ui.Toggle(FreeCam.InvertY, "Invert Y");
            GUILayout.BeginHorizontal();
            FreeCam.LockYaw = Ui.Toggle(FreeCam.LockYaw, "Lock yaw");
            FreeCam.LockPitch = Ui.Toggle(FreeCam.LockPitch, "Lock pitch");
            FreeCam.LockRoll = Ui.Toggle(FreeCam.LockRoll, "Lock roll");
            GUILayout.EndHorizontal();
            FreeCam.LockHeight = Ui.Toggle(FreeCam.LockHeight, "Lock height (W, A, S and D stay level; Q and E still move)");
            GUILayout.BeginHorizontal();
            Ui.Label("Move only along:");
            foreach (FreeCam.AxisLock a in System.Enum.GetValues(typeof(FreeCam.AxisLock)))
            {
                if (Ui.Toggle(FreeCam.MoveAxis == a, a == FreeCam.AxisLock.None ? "any" : a.ToString(), GUI.skin.button)) FreeCam.MoveAxis = a;
            }
            GUILayout.EndHorizontal();
        }

        private static void FramingSection()
        {
            Ui.Label("Guide (G):");
            GUILayout.BeginHorizontal();
            int shown = 0;
            foreach (Grid g in System.Enum.GetValues(typeof(Grid)))
            {
                if (shown++ == 4)
                {
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                }
                if (Ui.Toggle(GridMode == g, g.ToString(), GUI.skin.button) && GridMode != g)
                {
                    GridMode = g;
                    GuideHidden = false;
                }
            }
            GUILayout.EndHorizontal();
            GuideHidden = Ui.Toggle(GuideHidden, "Hide the guide (hold G)");
        }

        private static void PresetsSection()
        {
            Ui.Label("Click a name to rename it.");
            for (int i = 0; i < Plugin.CameraPresets.Length; i++)
            {
                GUILayout.BeginHorizontal();
                string name = PresetName(i);
                string typed = GUILayout.TextField(name, 32, GUILayout.Width(150));
                if (typed != name) Plugin.CameraPresetNames[i].Value = typed.Trim() == $"Preset {i + 1}" ? "" : typed;
                GUI.enabled = Plugin.CameraPresets[i].Value.Length > 0;
                if (Ui.Button("Load"))
                {
                    Toast(FreeCam.PresetFromText(Plugin.CameraPresets[i].Value) ? $"{PresetName(i)} loaded" : $"{PresetName(i)} is damaged");
                }
                GUI.enabled = true;
                if (Ui.Button("Save"))
                {
                    Plugin.CameraPresets[i].Value = FreeCam.PresetToText();
                    Toast($"{PresetName(i)} saved");
                }
                GUILayout.EndHorizontal();
            }
        }

        private static string PresetName(int i)
        {
            string n = Plugin.CameraPresetNames[i].Value;
            return string.IsNullOrEmpty(n) ? $"Preset {i + 1}" : n;
        }

        private static void PlayersSection()
        {
            bool anyPlayer = false;
            foreach (Player pl in Player.GetAllPlayers())
            {
                if (pl == Player.m_localPlayer || !pl.GetComponent<ZNetView>() || pl.GetComponent<ZNetView>().GetZDO() == null) continue;
                anyPlayer = true;
                GUILayout.BeginHorizontal();
                Ui.Label(pl.GetPlayerName(), GUILayout.Width(110));
                if (Ui.Button("Go to")) GoTo(pl);
                if (Ui.Button("Follow")) { GoTo(pl); Toast(FreeCam.AttachTo(pl.GetComponent<ZNetView>(), FreeCam.AttachMode.Follow)); }
                if (Ui.Button("Eyes")) { CameraPath.Follow = false; FreeCam.UseOriginal = false; Toast(FreeCam.AttachTo(pl.GetComponent<ZNetView>(), FreeCam.AttachMode.Pov)); }
                GUILayout.EndHorizontal();
            }
            if (!anyPlayer) Ui.Label("No players at this time.");
        }

        private static void EnvironmentSection()
        {
            // Any change here is applied instantly, even while paused.
            var before = (ReplaySession.FollowRecordedTime, ReplaySession.TimeOverride, ReplaySession.FollowRecordedWeather, ReplaySession.WeatherOverride);
            if (CameraPath.Keys.Exists(k => k.day >= 0f || k.weather.Length > 0)) Ui.Label("Camera keys that set the time or weather override these.");
            ReplaySession.WindOverride = Ui.Toggle(ReplaySession.WindOverride, "Set the wind");
            if (ReplaySession.WindOverride)
            {
                ReplaySession.WindAngle = Slider("Direction (°)", ReplaySession.WindAngle, 0f, 360f, "0", 0f);
                ReplaySession.WindStrength = Slider("Strength", ReplaySession.WindStrength, 0f, 1f, "0.00", 0.5f);
            }
            // This and the level of detail are kept in the config, so they hold for every replay.
            Plugin.HideWindLines.Value = Ui.Toggle(Plugin.HideWindLines.Value, "Hide the wind lines and the dust in the air");
            bool lodOn = Plugin.ReplayLodBias.Value > 0f;
            if (Ui.Toggle(lodOn, "Set the level of detail (far objects)") != lodOn) Plugin.ReplayLodBias.Value = lodOn ? 0f : 7f;
            if (Plugin.ReplayLodBias.Value > 0f)
            {
                float lod = Mathf.Round(Slider("Level of detail", Mathf.Clamp(Plugin.ReplayLodBias.Value, 1f, 7f), 1f, 7f, "0", 7f));
                if (lod != Plugin.ReplayLodBias.Value) Plugin.ReplayLodBias.Value = lod;
            }
            ReplaySession.FollowRecordedTime = Ui.Toggle(ReplaySession.FollowRecordedTime, "Time of day follows the recording");
            if (!ReplaySession.FollowRecordedTime)
            {
                ReplaySession.TimeOverride = Slider($"Time {DayClock(ReplaySession.TimeOverride)}", ReplaySession.TimeOverride, 0f, 1f, "0.000", 0.5f);
                Ui.Label("Camera keys that set the time of day override this.");
            }
            ReplaySession.FollowRecordedWeather = Ui.Toggle(ReplaySession.FollowRecordedWeather, "Weather follows the recording");
            if (!ReplaySession.FollowRecordedWeather)
            {
                _weatherScroll = GUILayout.BeginScrollView(_weatherScroll, GUILayout.Height(140));
                foreach (string w in Weathers())
                {
                    if (Ui.Toggle(ReplaySession.WeatherOverride == w, w, GUI.skin.button)) ReplaySession.WeatherOverride = w;
                }
                GUILayout.EndScrollView();
            }
            if (before != (ReplaySession.FollowRecordedTime, ReplaySession.TimeOverride, ReplaySession.FollowRecordedWeather, ReplaySession.WeatherOverride))
            {
                ReplaySession.EnvironmentChanged();
            }
        }

        private static void HudSection()
        {
            CombatHud = Ui.Toggle(CombatHud, "Show health bars and damage numbers (rest of the HUD stays hidden)");
            if (Hud.instance) Hud.instance.m_userHidden = !Ui.Toggle(!Hud.instance.m_userHidden, "Show the normal game HUD (same as Ctrl+F3)");
            ShowStatus = Ui.Toggle(ShowStatus, "Timeline and status line (T)");
            ReplaySession.UsePose = Ui.Toggle(ReplaySession.UsePose, $"Exact pose for the recording player and their vehicle ({ReplaySession.Data.Poses.Count} + {ReplaySession.Data.Parts.Count} tracks)");
            ReplaySession.UseHiFi = Ui.Toggle(ReplaySession.UseHiFi, $"High-rate motion (H) ({ReplaySession.Data.HiFi.Count} tracks)");
        }

        private static string _bitrateText = "";
        private static int _bitrateShown = -1;

        private static void ExportSection()
        {
            GUILayout.BeginHorizontal();
            Ui.Label("Range:");
            foreach (Exporter.Span sp in System.Enum.GetValues(typeof(Exporter.Span)))
            {
                string label = sp switch
                {
                    Exporter.Span.CameraPath => "Camera path",
                    Exporter.Span.PlayheadToEnd => "Playhead to end",
                    Exporter.Span.Selection => "Selection",
                    _ => "Whole replay",
                };
                if (Ui.Toggle(Exporter.Range == sp, label, GUI.skin.button)) Exporter.Range = sp;
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            Ui.Label("Frame rate:");
            foreach (int f in new[] { 24, 30, 60, 120, 144 })
            {
                if (Ui.Toggle(Plugin.ExportFps.Value == f, f.ToString(), GUI.skin.button)) Plugin.ExportFps.Value = f;
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            Ui.Label("Size:");
            for (int k = 1; k <= 3; k++)
            {
                if (Ui.Toggle(Plugin.ExportScale.Value == k, $"{k}x ({Screen.width * k}x{Screen.height * k})", GUI.skin.button)) Plugin.ExportScale.Value = k;
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            Ui.Label("Codec:");
            foreach (Plugin.Codec c in (Plugin.Codec[])System.Enum.GetValues(typeof(Plugin.Codec)))
            {
                string label = c == Plugin.Codec.Auto ? $"Auto ({Exporter.CodecName(Exporter.AutoCodec())})" : Exporter.CodecName(c);
                // Choosing a codec puts the bitrate back to that codec's usual.
                if (Ui.Toggle(Plugin.ExportCodec.Value == c, label, GUI.skin.button) && Plugin.ExportCodec.Value != c)
                {
                    Plugin.ExportCodec.Value = c;
                    Plugin.ExportBitrate.Value = 0;
                }
            }
            GUILayout.EndHorizontal();
            if (Plugin.ExportCodec.Value == Plugin.Codec.ProRes) Ui.Label("Bitrate: set by ProRes 422 HQ");
            else
            {
                // Applied as typed; the box shows the usual again when a codec is chosen.
                GUILayout.BeginHorizontal();
                Ui.Label("Bitrate (Kbps):", GUILayout.ExpandWidth(false));
                int kbps = Exporter.MenuKbps();
                if (kbps != _bitrateShown)
                {
                    _bitrateShown = kbps;
                    _bitrateText = kbps.ToString();
                }
                string typedRate = GUILayout.TextField(_bitrateText, 7, GUILayout.Width(80));
                if (typedRate != _bitrateText)
                {
                    _bitrateText = typedRate;
                    if (int.TryParse(typedRate, out int v) && v >= 100)
                    {
                        Plugin.ExportBitrate.Value = v;
                        _bitrateShown = Exporter.MenuKbps();
                    }
                }
                int most = Exporter.MaxKbps(Exporter.MenuCodec());
                Ui.Label(Plugin.ExportBitrate.Value > most ? $"{Exporter.CodecName(Exporter.MenuCodec())} goes up to {most}"
                    : Plugin.ExportBitrate.Value > 0 ? "set manually" : "usual for this codec and size");
                GUILayout.EndHorizontal();
            }
            Plugin.ExportAudio.Value = Ui.Toggle(Plugin.ExportAudio.Value, "Sound (plays the range again in real time afterwards)");
            Plugin.ExportOpen.Value = Ui.Toggle(Plugin.ExportOpen.Value, "Show the video in File Explorer when it's done");
            bool ff = Exporter.FindFfmpeg() != null;
            Ui.Label(ff ? $"Output: {(Plugin.ExportCodec.Value == Plugin.Codec.ProRes ? "MOV" : "MP4")} (FFmpeg found)" : Exporter.NeedFfmpeg);
            if (!ff && Ui.Button("Install FFmpeg (WinGet)")) Notify(Exporter.InstallFfmpeg());
            if (Exporter.RangeFor(Exporter.Range, out float es, out float ee))
            {
                Ui.Label($"{Clock(es)} to {Clock(ee)}" + (Exporter.Range == Exporter.Span.CameraPath ? $", {CameraPath.OutputTime(ee) - CameraPath.OutputTime(es):0.0} s of video (speed track)" : ""));
            }
            GUILayout.BeginHorizontal();
            if (Ui.Button("Start export (F10)")) StartExport();
            if (Ui.Button("Screenshot (F9)")) Screenshot();
            if (Ui.Button("Open folder"))
            {
                System.IO.Directory.CreateDirectory(Plugin.ExportDir);
                Application.OpenURL("file:///" + Plugin.ExportDir.Replace('\\', '/'));
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            Ui.Label("Screenshot size:");
            for (int k = 1; k <= 4; k++)
            {
                if (Ui.Toggle(Plugin.ScreenshotScale.Value == k, $"{k}x", GUI.skin.button)) Plugin.ScreenshotScale.Value = k;
            }
            GUILayout.EndHorizontal();
            Picture.Brightness = Slider("Brightness", Picture.Brightness, -0.5f, 0.5f, "0.00", 0f);
            Picture.Exposure = Slider("Exposure", Picture.Exposure, -3f, 3f, "0.00", 0f);
            FreeCam.FlashOn = Ui.Toggle(FreeCam.FlashOn, "Camera flash on screenshots");
            if (FreeCam.FlashOn)
            {
                FreeCam.FlashStrength = Slider("Flash strength", FreeCam.FlashStrength, 0.1f, 8f, "0.0", 2f);
                FreeCam.FlashRange = Slider("Flash reach (m)", FreeCam.FlashRange, 2f, 100f, "0", 25f);
                FreeCam.FlashPreview = Ui.Toggle(FreeCam.FlashPreview, "Keep it lit to line up the shot");
            }
            if (Exporter.Status.Length > 0) Ui.Label(Exporter.Status);
        }

        private static void InfoSection()
        {
            Ui.Label($"{ReplaySession.AliveCount} objects, {ReplaySession.RpcsApplied} RPCs replayed, {ReplaySession.RpcErrors} RPC errors");
            if (!_confirmExit)
            {
                if (Ui.Button("Exit replay"))
                {
                    _confirmExit = true;
                    _scroll.y = 1e7f; // this section is last, and the scroll view stops at its end
                }
            }
            else
            {
                GUILayout.BeginHorizontal();
                Ui.Label("Leave the replay?");
                if (Ui.Button("Cancel")) _confirmExit = false;
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (Ui.Button("Save and exit")) { _confirmExit = false; Game.instance?.Logout(save: false); }
                if (Ui.Button("Exit without saving"))
                {
                    _confirmExit = false;
                    CameraPath.RevertFile();
                    Game.instance?.Logout(save: false);
                }
                GUILayout.EndHorizontal();
                Ui.Label("Without saving: camera keys, bookmarks and the camera view go back to how they were when this replay opened.");
            }
        }

        // Right-click anywhere on the row: back to the default. A slider grabs any mouse button, so the
        // click is read before it, and its grab is let go after.
        private static float Slider(string label, float v, float min, float max, string fmt, float def)
        {
            Event e = Event.current;
            bool rightDown = e.type == EventType.MouseDown && e.button == 1;
            Vector2 at = e.mousePosition;
            GUILayout.BeginHorizontal();
            Ui.Label($"{label}: {v.ToString(fmt)}", GUILayout.Width(170));
            v = GUILayout.HorizontalSlider(v, min, max);
            GUILayout.EndHorizontal();
            if (rightDown && GUILayoutUtility.GetLastRect().Contains(at))
            {
                v = def;
                GUIUtility.hotControl = 0;
                e.Use();
            }
            return v;
        }

        private static void DrawGrid()
        {
            if (GridMode == Grid.Off || GuideHidden) return;
            float w = Screen.width, h = Screen.height;
            GUI.color = new Color(1f, 1f, 1f, 0.45f);
            switch (GridMode)
            {
                case Grid.Thirds:
                    Lines(w, h, 1f / 3f, 2f / 3f);
                    break;
                case Grid.Golden:
                    Lines(w, h, 0.382f, 0.618f);
                    break;
                case Grid.Center:
                    GUI.DrawTexture(new Rect(w / 2f - 0.5f, 0, 1, h), Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(0, h / 2f - 0.5f, w, 1), Texture2D.whiteTexture);
                    break;
                case Grid.Safe: // action safe and title safe
                    Outline(w * 0.9f, h * 0.9f, w, h);
                    Outline(w * 0.8f, h * 0.8f, w, h);
                    break;
                case Grid.Wide: // 2.39:1
                    Outline(w, Mathf.Min(h, w / 2.39f), w, h);
                    break;
                case Grid.Vertical: // 9:16
                    Outline(Mathf.Min(w, h * 9f / 16f), h, w, h);
                    break;
                case Grid.Horizon:
                    Camera cam = ViewCamera;
                    if (cam)
                    {
                        // How far the world's horizon is turned on screen by the camera's roll.
                        float tilt = Mathf.Atan2(Vector3.Dot(Vector3.up, cam.transform.right), Vector3.Dot(Vector3.up, cam.transform.up)) * Mathf.Rad2Deg;
                        Matrix4x4 saved = GUI.matrix;
                        GUIUtility.RotateAroundPivot(tilt, new Vector2(w / 2f, h / 2f));
                        GUI.DrawTexture(new Rect(-w, h / 2f - 0.5f, w * 3f, 1), Texture2D.whiteTexture);
                        GUI.matrix = saved;
                    }
                    break;
            }
            GUI.color = Color.white;
        }

        private static void Outline(float bw, float bh, float w, float h)
        {
            float x = (w - bw) / 2f, y = (h - bh) / 2f;
            GUI.DrawTexture(new Rect(x, y, bw, 1), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x, y + bh - 1f, bw, 1), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x, y, 1, bh), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x + bw - 1f, y, 1, bh), Texture2D.whiteTexture);
        }

        private static void Lines(float w, float h, float a, float b)
        {
            GUI.DrawTexture(new Rect(w * a, 0, 1, h), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(w * b, 0, 1, h), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, h * a, w, 1), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, h * b, w, 1), Texture2D.whiteTexture);
        }

        private static string EaseName(CameraPath.Ease e) =>
            e == CameraPath.Ease.EaseInOut ? "Ease in/out" : e == CameraPath.Ease.EaseIn ? "Ease in" : e == CameraPath.Ease.EaseOut ? "Ease out" : e.ToString();

        private static string SpeedText() => ReplaySession.PathSpeed ? $"{ReplaySession.PlaySpeed:0.##}x (path)" : $"{ReplaySession.Speed:0.##}x";

        private static string Clock(float s) => $"{(int)s / 60:00}:{s % 60f:00.0}";

        private static string DayClock(float f)
        {
            float hours = f * 24f;
            return $"{(int)hours:00}:{(int)((hours % 1f) * 60f):00}";
        }
    }
}
