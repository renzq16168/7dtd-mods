using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using UnityEngine;

namespace SummonBloodMoonMod
{
    // =====================================================================
    //  SummonBloodMoon v1.1.0  -  7 Days to Die V3.5 b16
    //  Summon a blood moon horde on demand to test your shelter, instead
    //  of waiting for day 7 / 14 / 21... Uses the game's own
    //  AIDirectorBloodMoonComponent.SetForToday(keepNextDay), so the
    //  originally scheduled blood moon day is preserved and restored
    //  after the summoned horde ends. Server side only.
    // =====================================================================
    public class ModInit : IModApi
    {
        public const string Version = "1.1.0";
        public static string ModDirectory = "";

        public void InitMod(Mod _modInstance)
        {
            ModDirectory = _modInstance != null ? _modInstance.Path : string.Empty;
            try
            {
                Settings.Load(ModDirectory);
            }
            catch (Exception ex)
            {
                Log.Warning("[SummonBloodMoon] settings.xml load failed, using defaults: " + ex.Message);
                Settings.ResetToDefaults();
            }
            ModEvents.ChatMessage.RegisterHandler(OnChatMessage);
            try
            {
                GameObject go = new GameObject("SummonBloodMoonDialog");
                go.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<BloodMoonDialog>();
            }
            catch (Exception ex)
            {
                Log.Warning("[SummonBloodMoon] Dialog creation failed: " + ex.Message);
            }
            Log.Out("[SummonBloodMoon] v" + Version + " loaded for 7DTD V3.5 b16. Hotkey " + Settings.Current.Hotkey
                + " opens dialog. Chat: /bloodmoon [now|tonight|stop|status]");
        }

        private static ModEvents.EModEventResult OnChatMessage(ref ModEvents.SChatMessageData _data)
        {
            string msg = _data.Message;
            if (string.IsNullOrWhiteSpace(msg))
            {
                return ModEvents.EModEventResult.Continue;
            }
            string trimmed = msg.Trim();
            int spaceIdx = trimmed.IndexOfAny(new char[] { ' ', '\t' });
            string cmd = spaceIdx >= 0 ? trimmed.Substring(0, spaceIdx) : trimmed;
            if (cmd.Equals("/bloodmoon", StringComparison.OrdinalIgnoreCase) ||
                cmd.Equals("/血月", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    BloodMoonEngine.HandleChatCommand(_data.ClientInfo, _data.SenderEntityId, trimmed);
                }
                catch (Exception ex)
                {
                    Log.Warning("[SummonBloodMoon] Chat command error: " + ex);
                }
                return ModEvents.EModEventResult.StopHandlersAndVanilla;
            }
            return ModEvents.EModEventResult.Continue;
        }
    }

    public class Settings
    {
        public static Settings Current = new Settings();

        // /bloodmoon now jumps the clock to dusk so the horde starts at once.
        public bool JumpToDuskOnSummon = true;
        // Keep the originally scheduled blood moon day after the test.
        public bool KeepOriginalSchedule = true;
        // Announce the summon to every player.
        public bool BroadcastMessage = true;
        // Hotkey that opens the summon dialog (Unity KeyCode name).
        public bool HotkeyEnabled = true;
        public KeyCode Hotkey = KeyCode.F10;

        public static void ResetToDefaults()
        {
            Current = new Settings();
        }

        public static void Load(string modPath)
        {
            Current = new Settings();
            if (string.IsNullOrEmpty(modPath))
            {
                return;
            }
            string path = Path.Combine(Path.Combine(modPath, "Config"), "settings.xml");
            if (!File.Exists(path))
            {
                return;
            }
            XmlDocument doc = new XmlDocument();
            doc.Load(path);
            XmlNodeList nodes = doc.SelectNodes("//property");
            if (nodes == null)
            {
                return;
            }
            foreach (XmlNode node in nodes)
            {
                if (node.Attributes == null) continue;
                XmlAttribute nameAttr = node.Attributes["name"];
                XmlAttribute valueAttr = node.Attributes["value"];
                if (nameAttr == null || valueAttr == null) continue;
                if (nameAttr.Value == "Hotkey")
                {
                    try
                    {
                        Current.Hotkey = (KeyCode)Enum.Parse(typeof(KeyCode), valueAttr.Value, true);
                    }
                    catch
                    {
                    }
                    continue;
                }
                bool v;
                if (!bool.TryParse(valueAttr.Value, out v)) continue;
                switch (nameAttr.Value)
                {
                    case "JumpToDuskOnSummon": Current.JumpToDuskOnSummon = v; break;
                    case "KeepOriginalSchedule": Current.KeepOriginalSchedule = v; break;
                    case "BroadcastMessage": Current.BroadcastMessage = v; break;
                    case "HotkeyEnabled": Current.HotkeyEnabled = v; break;
                }
            }
        }
    }

    public static class BloodMoonEngine
    {
        public static bool IsServerSide(World world)
        {
            if (world == null || world.IsRemote())
            {
                return false;
            }
            ConnectionManager cm = SingletonMonoBehaviour<ConnectionManager>.Instance;
            return cm == null || cm.IsServer;
        }

        private static AIDirectorBloodMoonComponent GetComponent(World world)
        {
            if (world == null || world.aiDirector == null)
            {
                return null;
            }
            return world.aiDirector.BloodMoonComponent;
        }

        public static string StatusText(World world)
        {
            AIDirectorBloodMoonComponent bm = GetComponent(world);
            if (bm == null)
            {
                return "血月系统尚未就绪（世界还没加载完）。";
            }
            var t = GameUtils.WorldTimeToElements(world.worldTime);
            return "当前第 " + t.Days + " 天 " + t.Hours.ToString("00") + ":" + t.Minutes.ToString("00")
                + "，血月日=" + bm.bmDay
                + "，状态=" + (bm.BloodMoonActive ? "血月进行中" : "未进行")
                + "，黄昏 " + bm.duskHour + ":00 开始，黎明 " + bm.dawnHour + ":00 结束"
                + "，每名玩家同时最多 " + AIDirectorBloodMoonComponent.BloodMoonEnemyCount + " 只血月僵尸。";
        }

        // Returns a human readable result. jumpToDusk=false means tonight.
        public static string Summon(World world, bool jumpToDusk)
        {
            AIDirectorBloodMoonComponent bm = GetComponent(world);
            if (bm == null)
            {
                return "血月系统尚未就绪，请进世界后再试。";
            }
            if (bm.BloodMoonActive)
            {
                return "血月已经在进行中了，不用重复召唤。";
            }
            if (!GameStats.GetBool(EnumGameStats.IsSpawnEnemies))
            {
                return "警告：当前世界设置关闭了敌人生成（IsSpawnEnemies=false），召唤了也不会刷僵尸。先在世界设置里打开敌人生成。";
            }

            var t = GameUtils.WorldTimeToElements(world.worldTime);
            int day = t.Days;
            int hour = t.Hours;
            bool afterMidnight = hour < bm.dawnHour;

            if (afterMidnight)
            {
                // Early morning belongs to last night: make yesterday the
                // blood moon day so the horde runs until dawn today.
                if (Settings.Current.KeepOriginalSchedule && bm.bmDay > 0 && bm.bmDay != day - 1)
                {
                    bm.bmDayNextOverride = bm.bmDay;
                }
                bm.SetDay(day - 1);
            }
            else
            {
                bool changed = bm.SetForToday(Settings.Current.KeepOriginalSchedule);
                if (!changed && bm.bmDay != day)
                {
                    bm.SetDay(day);
                }
            }

            string when;
            if (jumpToDusk && Settings.Current.JumpToDuskOnSummon && !afterMidnight && hour < bm.duskHour)
            {
                ulong target = GameUtils.DayTimeToWorldTime(day, bm.duskHour, 0);
                world.SetTimeJump(target, false);
                when = "时间已跳到今天 " + bm.duskHour + ":00，尸潮马上开始";
            }
            else if (afterMidnight || hour >= bm.duskHour)
            {
                when = "尸潮马上开始（到黎明 " + bm.dawnHour + ":00 结束）";
            }
            else
            {
                when = "今晚 " + bm.duskHour + ":00 尸潮准时到达";
            }

            Log.Out("[SummonBloodMoon] Blood moon summoned. day=" + day + " hour=" + hour
                + " bmDay=" + bm.bmDay + " override=" + bm.bmDayNextOverride);
            string msg = "血月已召唤！" + when + "。守住你的庇护所，祝好运。";
            if (AIDirectorBloodMoonComponent.BloodMoonEnemyCount <= 0)
            {
                msg += "（注意：当前血月僵尸数量设置为 0，可能不会刷怪，请检查世界设置。）";
            }
            if (Settings.Current.BroadcastMessage)
            {
                Broadcast(world, msg);
            }
            return msg;
        }

        public static string Stop(World world)
        {
            AIDirectorBloodMoonComponent bm = GetComponent(world);
            if (bm == null)
            {
                return "血月系统尚未就绪。";
            }
            if (!bm.BloodMoonActive && !bm.IsBloodMoonTime(world.worldTime))
            {
                return "当前没有正在进行的血月。";
            }
            // EndBloodMoon restores the preserved schedule (bmDayNextOverride)
            // or recalculates the next day, and clears all horde parties.
            bm.EndBloodMoon();
            if (bm.IsBloodMoonTime(world.worldTime))
            {
                // No preserved schedule and today is still the blood moon
                // day: push the schedule forward so Tick does not restart it.
                bm.CalcNextDay();
                if (bm.IsBloodMoonTime(world.worldTime))
                {
                    var t = GameUtils.WorldTimeToElements(world.worldTime);
                    bm.SetDay(t.Days + 7);
                }
            }
            Log.Out("[SummonBloodMoon] Blood moon stopped by command. Next bmDay=" + bm.bmDay);
            string msg = "血月已被提前结束。已刷出的僵尸不会消失，但不会再有新的尸潮补充。下一个血月日：" + bm.bmDay + "。";
            if (Settings.Current.BroadcastMessage)
            {
                Broadcast(world, msg);
            }
            return msg;
        }

        // -------------------------------------------------------------
        //  Chat: /bloodmoon [now|tonight|stop|status]
        // -------------------------------------------------------------
        public static void HandleChatCommand(ClientInfo ci, int senderEntityId, string fullText)
        {
            GameManager gm = GameManager.Instance;
            World world = gm != null ? gm.World : null;
            if (!IsServerSide(world))
            {
                return;
            }
            string[] args = fullText.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "now";

            if (sub == "status" || sub == "状态")
            {
                SendPrivateReply(world, senderEntityId, StatusText(world));
                return;
            }
            if (!HasAdminPermission(world, ci, senderEntityId))
            {
                SendPrivateReply(world, senderEntityId, "只有管理员（或单机房主）可以召唤 / 结束血月。");
                return;
            }
            switch (sub)
            {
                case "now":
                case "现在":
                case "召唤":
                    SendPrivateReply(world, senderEntityId, Summon(world, true));
                    break;
                case "tonight":
                case "今晚":
                    SendPrivateReply(world, senderEntityId, Summon(world, false));
                    break;
                case "stop":
                case "停止":
                case "结束":
                    SendPrivateReply(world, senderEntityId, Stop(world));
                    break;
                default:
                    SendPrivateReply(world, senderEntityId, "用法：/bloodmoon now 立即召唤 | tonight 今晚召唤 | stop 提前结束 | status 状态");
                    break;
            }
        }

        private static bool HasAdminPermission(World world, ClientInfo ci, int entityId)
        {
            try
            {
                foreach (EntityPlayerLocal lp in world.GetLocalPlayers())
                {
                    if (lp != null && lp.entityId == entityId)
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            try
            {
                return ci != null && GameManager.Instance.adminTools != null &&
                       GameManager.Instance.adminTools.Users.GetUserPermissionLevel(ci) <= 0;
            }
            catch
            {
                return false;
            }
        }

        public static void Broadcast(World world, string message)
        {
            try
            {
                foreach (EntityPlayer player in world.GetPlayers())
                {
                    if (player != null)
                    {
                        SendPrivateReply(world, player.entityId, message);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[SummonBloodMoon] Broadcast failed: " + ex.Message);
            }
        }

        public static void SendPrivateReply(World world, int targetEntityId, string message)
        {
            try
            {
                Log.Out("[SummonBloodMoon->Entity " + targetEntityId + "] " + message);
                if (world == null)
                {
                    return;
                }
                bool isLocal = false;
                try
                {
                    foreach (EntityPlayerLocal lp in world.GetLocalPlayers())
                    {
                        if (lp != null && lp.entityId == targetEntityId)
                        {
                            isLocal = true;
                            break;
                        }
                    }
                }
                catch
                {
                }
                string full = "[血月召唤] " + message;
                if (isLocal)
                {
                    GameManager.Instance.ChatMessageClient(EChatType.Whisper, -1, full,
                        new List<int> { targetEntityId }, EMessageSender.Server,
                        GeneratedTextManager.BbCodeSupportMode.Supported);
                }
                else
                {
                    ConnectionManager cm = SingletonMonoBehaviour<ConnectionManager>.Instance;
                    ClientInfo ci = cm != null ? cm.Clients.ForEntityId(targetEntityId) : null;
                    if (ci != null)
                    {
                        ci.SendPackage(NetPackageManager.GetPackage<NetPackageChat>().Setup(
                            EChatType.Whisper, -1, full, new List<int> { targetEntityId },
                            EMessageSender.Server, GeneratedTextManager.BbCodeSupportMode.Supported));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[SummonBloodMoon] SendPrivateReply failed: " + ex.Message);
            }
        }
    }

    // Console: bloodmoon [now|tonight|stop|status]
    public class ConsoleCmdBloodMoon : ConsoleCmdAbstract
    {
        public override string[] getCommands()
        {
            return new string[] { "bloodmoon" };
        }

        public override string getDescription()
        {
            return "随时召唤血月尸潮测试庇护所强度（V3.5 b16）。";
        }

        public override string getHelp()
        {
            return "bloodmoon now | tonight | stop | status";
        }

        public override int DefaultPermissionLevel
        {
            get { return 0; }
        }

        public override bool IsExecuteOnClient
        {
            get { return false; }
        }

        public override void Execute(List<string> _params, CommandSenderInfo _senderInfo)
        {
            GameManager gm = GameManager.Instance;
            World world = gm != null ? gm.World : null;
            if (!BloodMoonEngine.IsServerSide(world))
            {
                Output("bloodmoon 必须在服务器端执行（单人游戏内可直接使用）。");
                return;
            }
            string sub = _params.Count > 0 ? _params[0].ToLowerInvariant() : "now";
            switch (sub)
            {
                case "now":
                    Output(BloodMoonEngine.Summon(world, true));
                    break;
                case "tonight":
                    Output(BloodMoonEngine.Summon(world, false));
                    break;
                case "stop":
                    Output(BloodMoonEngine.Stop(world));
                    break;
                default:
                    Output(BloodMoonEngine.StatusText(world));
                    break;
            }
        }

        private static void Output(string line)
        {
            try
            {
                SingletonMonoBehaviour<SdtdConsole>.Instance.Output(line);
            }
            catch
            {
            }
            Log.Out("[SummonBloodMoon] " + line);
        }
    }

    // =====================================================================
    //  Hotkey dialog (client side): press F10 (configurable), then click
    //  a button or press 1-4. Actions are dispatched to the server via
    //  the same chat command path, so admin checks still apply.
    // =====================================================================
    public class BloodMoonDialog : MonoBehaviour
    {
        private bool open;
        private string statusLine = "";

        private void Update()
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                Log.Warning("[SummonBloodMoon] Dialog update error: " + ex.Message);
            }
        }

        private void Tick()
        {
            if (!Settings.Current.HotkeyEnabled || GameManager.IsDedicatedServer)
            {
                return;
            }
            GameManager gm = GameManager.Instance;
            if (gm == null || gm.World == null || gm.gameStateManager == null
                || !gm.gameStateManager.IsGameStarted())
            {
                if (open) Close();
                return;
            }
            EntityPlayerLocal player = gm.World.GetPrimaryPlayer();
            if (player == null || player.IsDead() || player.IsSpectator)
            {
                if (open) Close();
                return;
            }

            if (open)
            {
                if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(Settings.Current.Hotkey))
                {
                    Close();
                    return;
                }
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1)) Choose(1);
                else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2)) Choose(2);
                else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3)) Choose(3);
                else if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4)) Choose(4);
                return;
            }

            if (Input.GetKeyDown(Settings.Current.Hotkey) && !IsUiBlocking())
            {
                Open(gm);
            }
        }

        private static bool IsUiBlocking()
        {
            try
            {
                LocalPlayerUI ui = LocalPlayerUI.primaryUI;
                if (ui == null || ui.windowManager == null)
                {
                    return true;
                }
                return ui.windowManager.IsModalWindowOpen()
                    || ui.windowManager.IsWindowOpen(XUiC_Chat.ID)
                    || ui.windowManager.IsWindowOpen(XUiC_InGameMenuWindow.ID);
            }
            catch
            {
                return true;
            }
        }

        private void Open(GameManager gm)
        {
            open = true;
            statusLine = BloodMoonEngine.IsServerSide(gm.World)
                ? BloodMoonEngine.StatusText(gm.World)
                : "选择操作后将发送给服务器执行（需要管理员权限）。";
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        private void Close()
        {
            open = false;
            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.Locked;
        }

        private void Choose(int choice)
        {
            GameManager gm = GameManager.Instance;
            if (gm == null || gm.World == null)
            {
                Close();
                return;
            }
            if (choice == 4 && BloodMoonEngine.IsServerSide(gm.World))
            {
                // Show status inside the dialog and keep it open.
                statusLine = BloodMoonEngine.StatusText(gm.World);
                return;
            }
            string cmd;
            switch (choice)
            {
                case 1: cmd = "/bloodmoon now"; break;
                case 2: cmd = "/bloodmoon tonight"; break;
                case 3: cmd = "/bloodmoon stop"; break;
                default: cmd = "/bloodmoon status"; break;
            }
            Close();
            Dispatch(gm, cmd);
        }

        private static void Dispatch(GameManager gm, string cmd)
        {
            EntityPlayerLocal player = gm.World.GetPrimaryPlayer();
            if (player == null)
            {
                return;
            }
            ConnectionManager cm = SingletonMonoBehaviour<ConnectionManager>.Instance;
            if (cm != null && cm.IsServer)
            {
                BloodMoonEngine.HandleChatCommand(null, player.entityId, cmd);
            }
            else
            {
                gm.ChatMessageServer(null, EChatType.Global, player.entityId, cmd, null, EMessageSender.None);
            }
        }

        private void OnGUI()
        {
            if (!open)
            {
                return;
            }
            try
            {
                Draw();
            }
            catch
            {
            }
        }

        private void Draw()
        {
            float w = 460f;
            float h = 380f;
            float x = (Screen.width - w) * 0.5f;
            float y = (Screen.height - h) * 0.5f;

            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = new Color(0.08f, 0.02f, 0.02f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
            GUI.color = new Color(0.75f, 0.15f, 0.15f, 1f);
            GUI.DrawTexture(new Rect(x, y, w, 3f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUIStyle title = new GUIStyle(GUI.skin.label)
            {
                fontSize = 24,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(1f, 0.45f, 0.4f) }
            };
            GUI.Label(new Rect(x, y + 14f, w, 36f), "血 月 召 唤", title);

            GUIStyle status = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true,
                normal = { textColor = new Color(0.9f, 0.85f, 0.8f) }
            };
            GUI.Label(new Rect(x + 24f, y + 54f, w - 48f, 44f), statusLine, status);

            GUIStyle button = new GUIStyle(GUI.skin.button)
            {
                fontSize = 18,
                alignment = TextAnchor.MiddleCenter
            };
            float bw = w - 80f;
            float bx = x + 40f;
            float by = y + 108f;
            if (GUI.Button(new Rect(bx, by, bw, 46f), "1. 马上血月", button)) Choose(1);
            if (GUI.Button(new Rect(bx, by + 56f, bw, 46f), "2. 定为今晚", button)) Choose(2);
            if (GUI.Button(new Rect(bx, by + 112f, bw, 46f), "3. 提前结束", button)) Choose(3);
            if (GUI.Button(new Rect(bx, by + 168f, bw, 46f), "4. 查看血月状态", button)) Choose(4);

            GUIStyle hint = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.7f, 0.7f, 0.7f) }
            };
            GUI.Label(new Rect(x, y + h - 30f, w, 22f),
                "点击按钮或按数字键 1-4 选择，Esc 关闭", hint);
        }
    }
}
