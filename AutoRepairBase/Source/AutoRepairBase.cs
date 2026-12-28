using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Xml;
using UnityEngine;

namespace AutoRepairBaseMod
{
    // =====================================================================
    //  AutoRepairBase v1.0.0  -  7 Days to Die V3.5 b16
    //  Periodically repairs damaged blocks inside every player's land
    //  claim area (the area that defines a player-built base). Server
    //  side only; block changes are broadcast with SetBlocksRPC, so in
    //  multiplayer only the server / host needs the DLL.
    //  No Harmony patches are used, only IModApi + ModEvents.
    // =====================================================================
    public class ModInit : IModApi
    {
        public const string Version = "1.0.0";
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
                Log.Warning("[AutoRepairBase] settings.xml load failed, using defaults: " + ex.Message);
                Settings.ResetToDefaults();
            }

            ModEvents.ChatMessage.RegisterHandler(OnChatMessage);
            ModEvents.WorldShuttingDown.RegisterHandler(OnWorldShuttingDown);

            try
            {
                GameObject go = new GameObject("AutoRepairBaseRunner");
                go.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<RepairRunner>();
            }
            catch (Exception ex)
            {
                Log.Warning("[AutoRepairBase] Runner creation failed: " + ex.Message);
            }

            Log.Out("[AutoRepairBase] v" + Version + " loaded for 7DTD V3.5 b16. " + Settings.Current.Describe());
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
            if (cmd.Equals("/autorepair", StringComparison.OrdinalIgnoreCase) ||
                cmd.Equals("/自动修复", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    RepairEngine.HandleChatCommand(_data.ClientInfo, _data.SenderEntityId, trimmed);
                }
                catch (Exception ex)
                {
                    Log.Warning("[AutoRepairBase] Chat command error: " + ex);
                }
                return ModEvents.EModEventResult.StopHandlersAndVanilla;
            }
            return ModEvents.EModEventResult.Continue;
        }

        private static void OnWorldShuttingDown(ref ModEvents.SWorldShuttingDownData _data)
        {
            RepairEngine.ResetAll();
        }
    }

    // =====================================================================
    //  Configuration (Config/settings.xml)
    // =====================================================================
    public class Settings
    {
        public static Settings Current = new Settings();

        public bool Enabled = true;
        // Seconds between the start of two repair passes over all claims.
        public float IntervalSeconds = 20f;
        // Each pass restores this percentage of a block's MaxDamage.
        // 100 (or FullRepair=true) restores the block completely.
        public int RepairPercentPerPass = 25;
        public bool FullRepair = false;
        // Vertical scan range relative to the land claim block.
        public int HeightBelowClaim = 20;
        public int HeightAboveClaim = 60;
        // If true, a claim is only repaired while its owner is online.
        public bool OnlyWhenOwnerOnline = false;
        // Repair doors / traps / workstations / containers too (same block
        // type, only the damage value changes, contents are untouched).
        public bool RepairTileEntityBlocks = true;
        public bool LogRepairs = true;
        // Per-frame scan budget so a big base never stalls the game.
        public int FrameTimeBudgetMs = 4;
        public int MaxBlocksPerPacket = 300;

        public static void ResetToDefaults()
        {
            Current = new Settings();
        }

        public string Describe()
        {
            return "Enabled=" + Enabled
                + " Interval=" + IntervalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + "s"
                + " RepairPerPass=" + (FullRepair ? "100% (full)" : RepairPercentPerPass + "%")
                + " Height=-" + HeightBelowClaim + "/+" + HeightAboveClaim
                + " OnlyWhenOwnerOnline=" + OnlyWhenOwnerOnline;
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
                Current.Apply(nameAttr.Value, valueAttr.Value);
            }
            Current.Clamp();
        }

        private void Apply(string name, string value)
        {
            switch (name)
            {
                case "Enabled": Enabled = ParseBool(value, Enabled); break;
                case "IntervalSeconds": IntervalSeconds = ParseFloat(value, IntervalSeconds); break;
                case "RepairPercentPerPass": RepairPercentPerPass = ParseInt(value, RepairPercentPerPass); break;
                case "FullRepair": FullRepair = ParseBool(value, FullRepair); break;
                case "HeightBelowClaim": HeightBelowClaim = ParseInt(value, HeightBelowClaim); break;
                case "HeightAboveClaim": HeightAboveClaim = ParseInt(value, HeightAboveClaim); break;
                case "OnlyWhenOwnerOnline": OnlyWhenOwnerOnline = ParseBool(value, OnlyWhenOwnerOnline); break;
                case "RepairTileEntityBlocks": RepairTileEntityBlocks = ParseBool(value, RepairTileEntityBlocks); break;
                case "LogRepairs": LogRepairs = ParseBool(value, LogRepairs); break;
                case "FrameTimeBudgetMs": FrameTimeBudgetMs = ParseInt(value, FrameTimeBudgetMs); break;
                case "MaxBlocksPerPacket": MaxBlocksPerPacket = ParseInt(value, MaxBlocksPerPacket); break;
            }
        }

        private void Clamp()
        {
            IntervalSeconds = Math.Max(2f, Math.Min(3600f, IntervalSeconds));
            RepairPercentPerPass = Math.Max(1, Math.Min(100, RepairPercentPerPass));
            HeightBelowClaim = Math.Max(0, Math.Min(120, HeightBelowClaim));
            HeightAboveClaim = Math.Max(0, Math.Min(200, HeightAboveClaim));
            FrameTimeBudgetMs = Math.Max(1, Math.Min(30, FrameTimeBudgetMs));
            MaxBlocksPerPacket = Math.Max(50, Math.Min(2000, MaxBlocksPerPacket));
        }

        private static bool ParseBool(string v, bool fallback)
        {
            bool r;
            return bool.TryParse(v, out r) ? r : fallback;
        }

        private static int ParseInt(string v, int fallback)
        {
            int r;
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) ? r : fallback;
        }

        private static float ParseFloat(string v, float fallback)
        {
            float r;
            return float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r) ? r : fallback;
        }
    }

    // =====================================================================
    //  Repair engine: incremental scan of every land claim area
    // =====================================================================
    public static class RepairEngine
    {
        private class ClaimScan
        {
            public Vector3i Center;
            public int MinX, MaxX, MinZ, MaxZ, MinY, MaxY;
            public int X, Z;
            public int ChunkCx = int.MinValue, ChunkCz = int.MinValue;
            public Chunk CachedChunk;
            public int Repaired;
            public long HealedHp;
        }

        private static readonly Queue<ClaimScan> scanQueue = new Queue<ClaimScan>();
        private static ClaimScan currentScan;
        private static readonly List<BlockChangeInfo> batch = new List<BlockChangeInfo>();
        private static float nextPassTime = -1f;
        private static bool forcePass;

        public static long TotalRepairedBlocks;
        public static int LastPassClaims;
        public static int LastPassRepaired;

        public static void ResetAll()
        {
            scanQueue.Clear();
            currentScan = null;
            batch.Clear();
            nextPassTime = -1f;
            forcePass = false;
        }

        public static bool IsServerSide(World world)
        {
            if (world == null || world.IsRemote())
            {
                return false;
            }
            ConnectionManager cm = SingletonMonoBehaviour<ConnectionManager>.Instance;
            return cm == null || cm.IsServer;
        }

        public static void RequestImmediatePass()
        {
            forcePass = true;
        }

        public static void Tick()
        {
            Settings s = Settings.Current;
            if (!s.Enabled && !forcePass)
            {
                return;
            }
            GameManager gm = GameManager.Instance;
            World world = gm != null ? gm.World : null;
            if (!IsServerSide(world))
            {
                return;
            }

            if (currentScan == null && scanQueue.Count == 0)
            {
                if (!forcePass && nextPassTime > 0f && Time.time < nextPassTime)
                {
                    return;
                }
                forcePass = false;
                nextPassTime = Time.time + s.IntervalSeconds;
                BuildScans(gm, world, s);
                if (scanQueue.Count == 0)
                {
                    return;
                }
            }

            Stopwatch sw = Stopwatch.StartNew();
            int columns = 0;
            while (true)
            {
                if (currentScan == null)
                {
                    if (scanQueue.Count == 0)
                    {
                        break;
                    }
                    currentScan = scanQueue.Dequeue();
                }
                if (ProcessColumn(world, s, currentScan))
                {
                    // scan finished
                    if (s.LogRepairs && currentScan.Repaired > 0)
                    {
                        Log.Out("[AutoRepairBase] Claim at " + currentScan.Center
                            + ": repaired " + currentScan.Repaired + " block(s), +"
                            + currentScan.HealedHp + " HP.");
                    }
                    LastPassRepaired += currentScan.Repaired;
                    TotalRepairedBlocks += currentScan.Repaired;
                    currentScan = null;
                }
                columns++;
                if (columns >= 16)
                {
                    columns = 0;
                    if (sw.ElapsedMilliseconds >= s.FrameTimeBudgetMs)
                    {
                        break;
                    }
                }
            }
            FlushBatch();
        }

        private static void BuildScans(GameManager gm, World world, Settings s)
        {
            LastPassClaims = 0;
            LastPassRepaired = 0;
            PersistentPlayerList players = gm.persistentPlayers;
            if (players == null || players.m_lpBlockMap == null || players.m_lpBlockMap.Count == 0)
            {
                return;
            }

            int claimSize = 41;
            try
            {
                int v = GameStats.GetInt(EnumGameStats.LandClaimSize);
                if (v > 0) claimSize = v;
            }
            catch
            {
            }
            int half = claimSize / 2;

            HashSet<Vector3i> seen = new HashSet<Vector3i>();
            foreach (KeyValuePair<Vector3i, PersistentPlayerData> entry in players.m_lpBlockMap)
            {
                Vector3i center = entry.Key;
                if (!seen.Add(center))
                {
                    continue;
                }
                if (s.OnlyWhenOwnerOnline && !IsOwnerOnline(world, entry.Value))
                {
                    continue;
                }
                ClaimScan scan = new ClaimScan();
                scan.Center = center;
                scan.MinX = center.x - half;
                scan.MaxX = center.x + half;
                scan.MinZ = center.z - half;
                scan.MaxZ = center.z + half;
                scan.MinY = Math.Max(1, center.y - s.HeightBelowClaim);
                scan.MaxY = Math.Min(254, center.y + s.HeightAboveClaim);
                scan.X = scan.MinX;
                scan.Z = scan.MinZ;
                scanQueue.Enqueue(scan);
                LastPassClaims++;
            }
        }

        private static bool IsOwnerOnline(World world, PersistentPlayerData owner)
        {
            if (owner == null || owner.EntityId < 0)
            {
                return false;
            }
            try
            {
                return world.GetEntity(owner.EntityId) as EntityPlayer != null;
            }
            catch
            {
                return false;
            }
        }

        // Processes one (x,z) column. Returns true when the scan is done.
        private static bool ProcessColumn(World world, Settings s, ClaimScan scan)
        {
            int wx = scan.X;
            int wz = scan.Z;

            Chunk chunk = GetChunk(world, scan, wx, wz);
            if (chunk != null)
            {
                int lx = World.toBlockXZ(wx);
                int lz = World.toBlockXZ(wz);
                for (int wy = scan.MinY; wy <= scan.MaxY; wy++)
                {
                    BlockValue bv = chunk.GetBlock(lx, wy, lz);
                    if (bv.damage <= 0 || bv.isair || bv.isTerrain || bv.ischild)
                    {
                        continue;
                    }
                    Block block = bv.Block;
                    if (block == null || block.MaxDamage <= 0)
                    {
                        continue;
                    }
                    string name = block.blockName ?? string.Empty;
                    // Never touch the claim block itself (a deactivated claim
                    // sits at 1 HP on purpose), beds or other claim markers.
                    if (name.IndexOf("keystone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("landclaim", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("bedroll", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("sleepingbag", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }
                    if (!s.RepairTileEntityBlocks)
                    {
                        try
                        {
                            if (chunk.GetTileEntity(World.toBlock(new Vector3i(wx, wy, wz))) != null)
                            {
                                continue;
                            }
                        }
                        catch
                        {
                        }
                    }

                    int heal;
                    if (s.FullRepair || s.RepairPercentPerPass >= 100)
                    {
                        heal = bv.damage;
                    }
                    else
                    {
                        heal = (int)Math.Ceiling(block.MaxDamage * s.RepairPercentPerPass / 100.0);
                        if (heal < 1) heal = 1;
                        if (heal > bv.damage) heal = bv.damage;
                    }
                    if (heal <= 0)
                    {
                        continue;
                    }

                    BlockValue target = bv;
                    target.damage = bv.damage - heal;
                    BlockChangeInfo info = new BlockChangeInfo(new BlockValueRef(new Vector3i(wx, wy, wz)), target, true);
                    info.bChangeDamage = true;
                    batch.Add(info);
                    scan.Repaired++;
                    scan.HealedHp += heal;
                    if (batch.Count >= s.MaxBlocksPerPacket)
                    {
                        FlushBatch();
                    }
                }
            }

            scan.X++;
            if (scan.X > scan.MaxX)
            {
                scan.X = scan.MinX;
                scan.Z++;
                if (scan.Z > scan.MaxZ)
                {
                    return true;
                }
            }
            return false;
        }

        private static Chunk GetChunk(World world, ClaimScan scan, int wx, int wz)
        {
            int cx = World.toChunkXZ(wx);
            int cz = World.toChunkXZ(wz);
            if (cx != scan.ChunkCx || cz != scan.ChunkCz)
            {
                scan.ChunkCx = cx;
                scan.ChunkCz = cz;
                try
                {
                    // Loaded chunks only; never force a synchronous disk read.
                    scan.CachedChunk = world.ChunkCache.GetChunkSync(cx, cz);
                }
                catch
                {
                    scan.CachedChunk = null;
                }
            }
            return scan.CachedChunk;
        }

        private static void FlushBatch()
        {
            if (batch.Count == 0)
            {
                return;
            }
            try
            {
                GameManager.Instance.SetBlocksRPC(batch);
            }
            catch (Exception ex)
            {
                Log.Warning("[AutoRepairBase] SetBlocksRPC failed: " + ex.Message);
            }
            batch.Clear();
        }

        // -------------------------------------------------------------
        //  Chat command: /autorepair [status|on|off|now]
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
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";

            if (sub == "status" || sub == "状态")
            {
                int claims = 0;
                try
                {
                    if (gm.persistentPlayers != null && gm.persistentPlayers.m_lpBlockMap != null)
                    {
                        claims = gm.persistentPlayers.m_lpBlockMap.Count;
                    }
                }
                catch
                {
                }
                SendPrivateReply(world, senderEntityId,
                    "自动修复建筑：" + (Settings.Current.Enabled ? "开启" : "关闭")
                    + "，每 " + Settings.Current.IntervalSeconds.ToString("0.#", CultureInfo.InvariantCulture)
                    + " 秒一轮，每轮恢复 " + (Settings.Current.FullRepair ? "100%" : Settings.Current.RepairPercentPerPass + "%")
                    + " 耐久。当前领地数 " + claims + "，累计已修复方块 " + TotalRepairedBlocks + "。");
                return;
            }

            if (!HasAdminPermission(world, ci, senderEntityId))
            {
                SendPrivateReply(world, senderEntityId, "只有管理员（或单机房主）可以开关自动修复。");
                return;
            }

            switch (sub)
            {
                case "on":
                case "开":
                    Settings.Current.Enabled = true;
                    RequestImmediatePass();
                    SendPrivateReply(world, senderEntityId, "自动修复建筑已开启，立即执行一轮。");
                    break;
                case "off":
                case "关":
                    Settings.Current.Enabled = false;
                    ResetAll();
                    SendPrivateReply(world, senderEntityId, "自动修复建筑已关闭（重启游戏后恢复 settings.xml 中的设置）。");
                    break;
                case "now":
                case "立即":
                    RequestImmediatePass();
                    SendPrivateReply(world, senderEntityId, "已触发立即修复一轮。");
                    break;
                default:
                    SendPrivateReply(world, senderEntityId, "用法：/autorepair status | on | off | now");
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

        public static void SendPrivateReply(World world, int targetEntityId, string message)
        {
            try
            {
                Log.Out("[AutoRepairBase->Entity " + targetEntityId + "] " + message);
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
                string full = "[自动修复] " + message;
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
                Log.Warning("[AutoRepairBase] SendPrivateReply failed: " + ex.Message);
            }
        }
    }

    // =====================================================================
    //  Console command: autorepair [status|on|off|now]
    // =====================================================================
    public class ConsoleCmdAutoRepair : ConsoleCmdAbstract
    {
        public override string[] getCommands()
        {
            return new string[] { "autorepair" };
        }

        public override string getDescription()
        {
            return "自动修复玩家领地内建筑的破损方块（V3.5 b16）。";
        }

        public override string getHelp()
        {
            return "autorepair status | on | off | now";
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
            string sub = _params.Count > 0 ? _params[0].ToLowerInvariant() : "status";
            switch (sub)
            {
                case "on":
                    Settings.Current.Enabled = true;
                    RepairEngine.RequestImmediatePass();
                    Output("AutoRepairBase enabled, running a pass now.");
                    break;
                case "off":
                    Settings.Current.Enabled = false;
                    RepairEngine.ResetAll();
                    Output("AutoRepairBase disabled.");
                    break;
                case "now":
                    RepairEngine.RequestImmediatePass();
                    Output("AutoRepairBase: immediate pass requested.");
                    break;
                default:
                    Output("AutoRepairBase v" + ModInit.Version + " " + Settings.Current.Describe()
                        + " TotalRepairedBlocks=" + RepairEngine.TotalRepairedBlocks);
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
            Log.Out("[AutoRepairBase] " + line);
        }
    }

    public class RepairRunner : MonoBehaviour
    {
        private void Update()
        {
            try
            {
                RepairEngine.Tick();
            }
            catch (Exception ex)
            {
                Log.Warning("[AutoRepairBase] Update error: " + ex.Message);
            }
        }
    }
}
