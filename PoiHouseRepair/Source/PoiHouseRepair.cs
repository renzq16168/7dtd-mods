using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using UnityEngine;

namespace PoiHouseRepairMod
{
    // =====================================================================
    //  PoiHouseRepair v1.0.0 - 7 Days to Die V3.5 b16
    //  Select a system house (POI) in game and restore it to its original
    //  prefab state: damaged blocks healed, missing/downgraded blocks
    //  rebuilt, paint restored. Player upgrades and placed tile entities
    //  (storage, workstations, bedrolls, land claims) are protected.
    //  Press F8 for the dialog, or use /house chat commands.
    // =====================================================================
    public class ModInit : IModApi
    {
        public const string Version = "1.0.0";
        public static string ModDirectory = "";

        public void InitMod(Mod _modInstance)
        {
            ModDirectory = _modInstance != null ? _modInstance.Path : string.Empty;
            try { Settings.Load(ModDirectory); }
            catch (Exception ex)
            {
                Log.Warning("[PoiHouseRepair] settings.xml load failed, using defaults: " + ex.Message);
                Settings.ResetToDefaults();
            }
            ModEvents.ChatMessage.RegisterHandler(OnChatMessage);
            try
            {
                GameObject go = new GameObject("PoiHouseRepairRunner");
                go.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<RepairRunner>();
                go.AddComponent<HouseDialog>();
            }
            catch (Exception ex)
            {
                Log.Warning("[PoiHouseRepair] Runner creation failed: " + ex.Message);
            }
            Log.Out("[PoiHouseRepair] v" + Version + " loaded for 7DTD V3.5 b16. Hotkey " + Settings.Current.Hotkey
                + " opens dialog. Chat: /house [select|scan|fix|status]");
        }

        private static ModEvents.EModEventResult OnChatMessage(ref ModEvents.SChatMessageData _data)
        {
            string msg = _data.Message;
            if (string.IsNullOrWhiteSpace(msg)) return ModEvents.EModEventResult.Continue;
            string trimmed = msg.Trim();
            int sp = trimmed.IndexOfAny(new char[] { ' ', '\t' });
            string cmd = sp >= 0 ? trimmed.Substring(0, sp) : trimmed;
            if (cmd.Equals("/house", StringComparison.OrdinalIgnoreCase) ||
                cmd.Equals("/修房", StringComparison.OrdinalIgnoreCase))
            {
                try { HouseEngine.HandleChatCommand(_data.ClientInfo, _data.SenderEntityId, trimmed); }
                catch (Exception ex) { Log.Warning("[PoiHouseRepair] Chat command error: " + ex); }
                return ModEvents.EModEventResult.StopHandlersAndVanilla;
            }
            return ModEvents.EModEventResult.Continue;
        }
    }

    public class Settings
    {
        public static Settings Current = new Settings();
        public bool HotkeyEnabled = true;
        public KeyCode Hotkey = KeyCode.F8;
        public bool ProtectTraderArea = true;
        public bool RestorePaint = true;
        public bool ProtectPlayerTileEntities = true;
        public int MaxSelectDistance = 48;
        public int CellsPerFrame = 4000;
        public int MaxBlocksPerPacket = 512;

        public static void ResetToDefaults() { Current = new Settings(); }

        public static void Load(string modPath)
        {
            Current = new Settings();
            if (string.IsNullOrEmpty(modPath)) return;
            string path = Path.Combine(Path.Combine(modPath, "Config"), "settings.xml");
            if (!File.Exists(path)) return;
            XmlDocument doc = new XmlDocument();
            doc.Load(path);
            XmlNodeList nodes = doc.SelectNodes("//property");
            if (nodes == null) return;
            foreach (XmlNode node in nodes)
            {
                if (node.Attributes == null) continue;
                XmlAttribute nameAttr = node.Attributes["name"];
                XmlAttribute valueAttr = node.Attributes["value"];
                if (nameAttr == null || valueAttr == null) continue;
                string name = nameAttr.Value;
                string val = valueAttr.Value;
                if (name == "Hotkey")
                {
                    try { Current.Hotkey = (KeyCode)Enum.Parse(typeof(KeyCode), val, true); } catch { }
                    continue;
                }
                bool b; int i;
                switch (name)
                {
                    case "HotkeyEnabled": if (bool.TryParse(val, out b)) Current.HotkeyEnabled = b; break;
                    case "ProtectTraderArea": if (bool.TryParse(val, out b)) Current.ProtectTraderArea = b; break;
                    case "RestorePaint": if (bool.TryParse(val, out b)) Current.RestorePaint = b; break;
                    case "ProtectPlayerTileEntities": if (bool.TryParse(val, out b)) Current.ProtectPlayerTileEntities = b; break;
                    case "MaxSelectDistance": if (int.TryParse(val, out i) && i > 0) Current.MaxSelectDistance = i; break;
                    case "CellsPerFrame": if (int.TryParse(val, out i) && i > 0) Current.CellsPerFrame = i; break;
                    case "MaxBlocksPerPacket": if (int.TryParse(val, out i) && i > 0) Current.MaxBlocksPerPacket = i; break;
                }
            }
        }
    }

    public class SelectedHouse
    {
        public Vector3i Origin;
        public string PrefabName;
    }

    public static class HouseEngine
    {
        private static readonly Dictionary<int, SelectedHouse> Selections = new Dictionary<int, SelectedHouse>();
        private static readonly Queue<RepairJob> Jobs = new Queue<RepairJob>();
        private static RepairJob activeJob;

        public static bool IsServerSide(World world)
        {
            if (world == null || world.IsRemote()) return false;
            ConnectionManager cm = SingletonMonoBehaviour<ConnectionManager>.Instance;
            return cm == null || cm.IsServer;
        }

        // ---------------- selection ----------------
        private static bool IsSystemPoi(PrefabInstance pi)
        {
            if (pi == null || pi.prefab == null || pi.location == null) return false;
            if (pi.boundingBoxSize.x < 4 || pi.boundingBoxSize.z < 4 || pi.boundingBoxSize.y < 3) return false;
            if (Settings.Current.ProtectTraderArea && IsTraderPoi(pi)) return false;
            return true;
        }

        private static bool IsTraderPoi(PrefabInstance pi)
        {
            if (pi.prefab.bTraderArea) return true;
            string n = pi.prefab.PrefabName ?? string.Empty;
            return n.StartsWith("trader", StringComparison.OrdinalIgnoreCase);
        }

        public static PrefabInstance FindHouse(World world, Vector3 playerPos)
        {
            PrefabInstance direct = null;
            try { direct = world.GetPOIAtPosition(playerPos); } catch { }
            if (IsSystemPoi(direct)) return direct;

            int r = Settings.Current.MaxSelectDistance;
            int px = Mathf.FloorToInt(playerPos.x);
            int pz = Mathf.FloorToInt(playerPos.z);
            List<PrefabInstance> near = new List<PrefabInstance>();
            try { world.GetPOIsAtXZ(px - r, px + r, pz - r, pz + r, near); } catch { }
            PrefabInstance best = null;
            float bestDist = float.MaxValue;
            foreach (PrefabInstance pi in near)
            {
                if (!IsSystemPoi(pi)) continue;
                Vector3i o = pi.boundingBoxPosition;
                Vector3i s = pi.boundingBoxSize;
                float cx = Mathf.Clamp(playerPos.x, o.x, o.x + s.x);
                float cz = Mathf.Clamp(playerPos.z, o.z, o.z + s.z);
                float dx = playerPos.x - cx, dz = playerPos.z - cz;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d < bestDist) { bestDist = d; best = pi; }
            }
            return bestDist <= r ? best : null;
        }

        private static PrefabInstance FindExact(World world, Vector3i origin)
        {
            List<PrefabInstance> list = new List<PrefabInstance>();
            try { world.GetPOIsAtXZ(origin.x, origin.x + 4, origin.z, origin.z + 4, list); } catch { }
            foreach (PrefabInstance pi in list)
            {
                if (pi != null && pi.boundingBoxPosition.x == origin.x &&
                    pi.boundingBoxPosition.y == origin.y && pi.boundingBoxPosition.z == origin.z &&
                    IsSystemPoi(pi))
                {
                    return pi;
                }
            }
            return null;
        }

        private static EntityPlayer FindPlayer(World world, int entityId)
        {
            foreach (EntityPlayer p in world.GetPlayers())
            {
                if (p != null && p.entityId == entityId) return p;
            }
            return null;
        }

        public static string Select(World world, int entityId)
        {
            EntityPlayer player = FindPlayer(world, entityId);
            if (player == null) return "找不到你的角色，请进世界后再试。";
            PrefabInstance pi = FindHouse(world, player.position);
            if (pi == null)
            {
                return "附近 " + Settings.Current.MaxSelectDistance + " 格内没有可选择的系统房"
                    + (Settings.Current.ProtectTraderArea ? "（商人区受保护，不可选择）" : "")
                    + "。走近一栋系统房再试。";
            }
            Selections[entityId] = new SelectedHouse
            {
                Origin = pi.boundingBoxPosition,
                PrefabName = pi.prefab.PrefabName
            };
            Vector3i o = pi.boundingBoxPosition;
            Vector3i s = pi.boundingBoxSize;
            return "已选择系统房：" + pi.prefab.PrefabName + "（原点 " + o.x + "," + o.y + "," + o.z
                + "，大小 " + s.x + "x" + s.y + "x" + s.z + "）。用 /house scan 扫描破损，或 /house fix 直接修复。";
        }

        public static string Status(World world, int entityId)
        {
            SelectedHouse sel;
            string jobInfo = activeJob != null
                ? "正在" + (activeJob.DryRun ? "扫描" : "修复") + "：" + activeJob.PrefabName
                  + "（" + (int)(activeJob.Progress01 * 100) + "%），队列中还有 " + Jobs.Count + " 个任务。"
                : "当前没有进行中的任务。";
            if (!Selections.TryGetValue(entityId, out sel))
            {
                return "尚未选择系统房。站在房屋里或走近房屋，用 /house select 选择。" + jobInfo;
            }
            return "已选：" + sel.PrefabName + "（原点 " + sel.Origin.x + "," + sel.Origin.y + "," + sel.Origin.z + "）。" + jobInfo;
        }

        public static string Enqueue(World world, int entityId, bool dryRun)
        {
            SelectedHouse sel;
            if (!Selections.TryGetValue(entityId, out sel))
            {
                string auto = Select(world, entityId);
                if (!Selections.TryGetValue(entityId, out sel)) return auto;
            }
            PrefabInstance pi = FindExact(world, sel.Origin);
            if (pi == null) return "所选房屋已找不到（可能离得太远或世界已变化），请重新 /house select。";
            Jobs.Enqueue(new RepairJob(pi, entityId, dryRun));
            return (dryRun ? "已开始扫描破损：" : "已开始修复：") + sel.PrefabName
                + (Jobs.Count > 1 || activeJob != null ? "（已排队，前面还有任务）" : "")
                + "，完成后会私聊报告结果。修复期间请留在房屋附近，保证区块加载。";
        }

        // ---------------- job pump (called by runner) ----------------
        public static void TickJobs(World world)
        {
            if (!IsServerSide(world)) return;
            if (activeJob == null)
            {
                if (Jobs.Count == 0) return;
                activeJob = Jobs.Dequeue();
            }
            int budget = Settings.Current.CellsPerFrame;
            while (budget-- > 0 && !activeJob.Finished)
            {
                if (activeJob.PhaseDone) activeJob.FinishPhase();
                else activeJob.ProcessNextCell(world);
            }
            if (activeJob.Finished)
            {
                string summary = activeJob.BuildSummary();
                Log.Out("[PoiHouseRepair] " + summary);
                SendPrivateReply(world, activeJob.TargetEntityId, summary);
                activeJob = null;
            }
        }

        // ---------------- chat ----------------
        public static void HandleChatCommand(ClientInfo ci, int senderEntityId, string fullText)
        {
            GameManager gm = GameManager.Instance;
            World world = gm != null ? gm.World : null;
            if (!IsServerSide(world)) return;
            string[] args = fullText.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            if (sub == "status" || sub == "状态")
            {
                SendPrivateReply(world, senderEntityId, Status(world, senderEntityId));
                return;
            }
            if (!HasAdminPermission(world, ci, senderEntityId))
            {
                SendPrivateReply(world, senderEntityId, "只有管理员（或单机房主）可以选择和修复系统房。");
                return;
            }
            switch (sub)
            {
                case "select": case "选择": case "选房":
                    SendPrivateReply(world, senderEntityId, Select(world, senderEntityId)); break;
                case "scan": case "扫描":
                    SendPrivateReply(world, senderEntityId, Enqueue(world, senderEntityId, true)); break;
                case "fix": case "repair": case "修复":
                    SendPrivateReply(world, senderEntityId, Enqueue(world, senderEntityId, false)); break;
                default:
                    SendPrivateReply(world, senderEntityId,
                        "用法：/house select 选择房屋 | scan 扫描破损 | fix 修复房屋 | status 状态"); break;
            }
        }

        private static bool HasAdminPermission(World world, ClientInfo ci, int entityId)
        {
            try
            {
                foreach (EntityPlayerLocal lp in world.GetLocalPlayers())
                {
                    if (lp != null && lp.entityId == entityId) return true;
                }
            }
            catch { }
            try
            {
                return ci != null && GameManager.Instance.adminTools != null &&
                       GameManager.Instance.adminTools.Users.GetUserPermissionLevel(ci) <= 0;
            }
            catch { return false; }
        }

        public static void SendPrivateReply(World world, int targetEntityId, string message)
        {
            try
            {
                Log.Out("[PoiHouseRepair->Entity " + targetEntityId + "] " + message);
                if (world == null) return;
                bool isLocal = false;
                try
                {
                    foreach (EntityPlayerLocal lp in world.GetLocalPlayers())
                    {
                        if (lp != null && lp.entityId == targetEntityId) { isLocal = true; break; }
                    }
                }
                catch { }
                string full = "[系统房修复] " + message;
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
                Log.Warning("[PoiHouseRepair] SendPrivateReply failed: " + ex.Message);
            }
        }
    }

    // =====================================================================
    //  Repair job: walks the prefab volume in two phases (parent blocks,
    //  then child blocks of multi-block structures), comparing each cell
    //  with the original prefab and restoring what is damaged/missing.
    // =====================================================================
    public class RepairJob
    {
        private readonly PrefabInstance pi;
        private readonly Vector3i origin;
        private readonly int sizeX, sizeY, sizeZ;
        public readonly string PrefabName;
        public readonly int TargetEntityId;
        public readonly bool DryRun;
        public bool Finished;
        public bool PhaseDone;

        private int phase; // 0 = parent blocks, 1 = child blocks
        private int lx, ly, lz;
        private long processedUnits;
        private readonly long totalUnits;
        private readonly List<BlockChangeInfo> batch = new List<BlockChangeInfo>();
        private Chunk cachedChunk;
        private int chunkCx = int.MinValue, chunkCz = int.MinValue;
        private readonly Dictionary<int, HashSet<int>> placeholderCache = new Dictionary<int, HashSet<int>>();

        private long damagedFixed, missingFixed, downgradeFixed, replacedFixed;
        private long matchedOk, keptUpgrades, protectedSkipped, skippedOther, unloadedSkipped, batchErrors;

        public double Progress01
        {
            get { return totalUnits > 0 ? (double)processedUnits / totalUnits : 1.0; }
        }

        public RepairJob(PrefabInstance poi, int targetEntityId, bool dryRun)
        {
            pi = poi;
            origin = poi.boundingBoxPosition;
            Vector3i bs = poi.boundingBoxSize;
            Vector3i ps = poi.prefab.size;
            sizeX = Math.Max(1, Math.Min(bs.x, ps.x));
            sizeY = Math.Max(1, Math.Min(bs.y, ps.y));
            sizeZ = Math.Max(1, Math.Min(bs.z, ps.z));
            PrefabName = poi.prefab.PrefabName;
            TargetEntityId = targetEntityId;
            DryRun = dryRun;
            totalUnits = (long)sizeX * sizeY * sizeZ * 2;
            try
            {
                if (pi.prefab.terrainFillerType == 0) pi.prefab.InitTerrainFillers();
            }
            catch (Exception ex)
            {
                Log.Warning("[PoiHouseRepair] InitTerrainFillers failed: " + ex.Message);
            }
        }

        public void FinishPhase()
        {
            FlushBatch();
            phase++;
            lx = 0; ly = 0; lz = 0;
            PhaseDone = false;
            chunkCx = int.MinValue; chunkCz = int.MinValue; cachedChunk = null;
            if (phase >= 2) Finished = true;
        }

        public void ProcessNextCell(World world)
        {
            if (Finished || PhaseDone) return;
            int curLx = lx, curLy = ly, curLz = lz;
            lx++;
            if (lx >= sizeX) { lx = 0; ly++; if (ly >= sizeY) { ly = 0; lz++; } }
            bool lastCell = lz >= sizeZ;
            processedUnits++;
            if (lastCell) PhaseDone = true;

            Vector3i wpos = new Vector3i(origin.x + curLx, origin.y + curLy, origin.z + curLz);
            if (wpos.y <= 0 || wpos.y >= 255 || pi.prefab == null) return;

            BlockValue prefabBv = pi.prefab.GetBlock(curLx, curLy, curLz);
            if (prefabBv.isair) return;
            if (phase == 0 && prefabBv.ischild) return;
            if (phase == 1 && !prefabBv.ischild) return;

            Block block = prefabBv.Block;
            if (block == null || block.IsSleeperBlock) { skippedOther++; return; }
            if (prefabBv.type == pi.prefab.terrainFillerType ||
                prefabBv.type == pi.prefab.terrainFiller2Type) { skippedOther++; return; }
            if (prefabBv.isTerrain || block.shape.IsTerrain()) { skippedOther++; return; }

            if (!EnsureChunk(world, wpos.x, wpos.z)) { unloadedSkipped++; return; }
            BlockValue cur = cachedChunk.GetBlock(World.toBlockXZ(wpos.x), wpos.y, World.toBlockXZ(wpos.z));
            Evaluate(wpos, prefabBv, cur);
        }

        private void Evaluate(Vector3i wpos, BlockValue prefabBv, BlockValue cur)
        {
            if (cur.type == prefabBv.type)
            {
                if (prefabBv.ischild)
                {
                    if (cur.rawData != prefabBv.rawData)
                    {
                        replacedFixed++;
                        if (!DryRun) QueueChange(wpos, prefabBv);
                    }
                    else matchedOk++;
                }
                else if (cur.damage > 0)
                {
                    damagedFixed++;
                    if (!DryRun) QueueChange(wpos, prefabBv);
                }
                else matchedOk++;
                return;
            }

            // World-gen placeholder variant of the original: keep, just heal.
            if (IsPlaceholderVariant(prefabBv, cur.type))
            {
                if (!cur.ischild && cur.damage > 0)
                {
                    damagedFixed++;
                    if (!DryRun) QueueChange(wpos, cur);
                }
                else keptUpgrades++;
                return;
            }

            // Downgraded by damage (cur upgrades back to prefab): restore original.
            if (!cur.ischild && cur.Block != null && IsUpgradeChainTarget(cur.Block, prefabBv.type))
            {
                downgradeFixed++;
                if (!DryRun) QueueChange(wpos, prefabBv);
                return;
            }

            // Player upgraded the original (wood -> steel): keep material, heal only.
            if (!cur.ischild && cur.Block != null && IsUpgradeChainTarget(prefabBv.Block, cur.type))
            {
                if (cur.damage > 0)
                {
                    damagedFixed++;
                    if (!DryRun) QueueChange(wpos, cur);
                }
                else keptUpgrades++;
                return;
            }

            // Missing or replaced by something else: restore, unless protected.
            if (IsProtectedBlock(wpos, cur)) { protectedSkipped++; return; }
            if (cur.isair) missingFixed++; else replacedFixed++;
            if (!DryRun) QueueChange(wpos, prefabBv);
        }

        private bool IsPlaceholderVariant(BlockValue orig, int worldType)
        {
            HashSet<int> set;
            if (!placeholderCache.TryGetValue(orig.type, out set))
            {
                set = new HashSet<int> { orig.type };
                try
                {
                    BlockPlaceholderMap bpm = BlockPlaceholderMap.Instance;
                    List<BlockPlaceholderMap.PlaceholderTarget> targets;
                    if (bpm != null && bpm.placeholders.TryGetValue(orig, out targets) && targets != null)
                    {
                        foreach (BlockPlaceholderMap.PlaceholderTarget t in targets) set.Add(t.blockValue.type);
                    }
                }
                catch { }
                placeholderCache[orig.type] = set;
            }
            return set.Contains(worldType);
        }

        private static bool IsUpgradeChainTarget(Block start, int targetType)
        {
            if (start == null) return false;
            HashSet<int> visited = new HashSet<int>();
            Block cur = start;
            while (cur != null && visited.Count < 24)
            {
                BlockValue next = cur.UpgradeBlock;
                if (next.isair || next.Block == null || next.type == 0) break;
                if (next.type == targetType) return true;
                if (!visited.Add(next.type)) break;
                cur = next.Block;
            }
            return false;
        }

        private bool IsProtectedBlock(Vector3i wpos, BlockValue cur)
        {
            if (cur.isair || cur.Block == null) return false;
            string name = cur.Block.blockName ?? string.Empty;
            if (name.IndexOf("keystone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("bedroll", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("sleepingbag", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("landclaim", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (Settings.Current.ProtectPlayerTileEntities)
            {
                try
                {
                    if (cachedChunk != null && cachedChunk.GetTileEntity(World.toBlock(wpos)) != null) return true;
                }
                catch { }
            }
            return false;
        }

        private bool EnsureChunk(World world, int wx, int wz)
        {
            int cx = World.toChunkXZ(wx);
            int cz = World.toChunkXZ(wz);
            if (cx != chunkCx || cz != chunkCz || cachedChunk == null)
            {
                chunkCx = cx; chunkCz = cz;
                cachedChunk = world.ChunkCache.GetChunkSync(cx, cz);
            }
            return cachedChunk != null;
        }

        private void QueueChange(Vector3i pos, BlockValue target)
        {
            target.damage = 0;
            BlockChangeInfo info = new BlockChangeInfo(new BlockValueRef(pos), target, true);
            if (Settings.Current.RestorePaint && pi.prefab != null)
            {
                try
                {
                    info.bChangeTexture = true;
                    info.textureFull = pi.prefab.GetTexture(pos.x - origin.x, pos.y - origin.y, pos.z - origin.z);
                }
                catch { }
            }
            batch.Add(info);
            if (batch.Count >= Settings.Current.MaxBlocksPerPacket) FlushBatch();
        }

        private void FlushBatch()
        {
            if (batch.Count == 0 || DryRun) { batch.Clear(); return; }
            try { GameManager.Instance.SetBlocksRPC(batch); }
            catch (Exception ex)
            {
                batchErrors++;
                Log.Warning("[PoiHouseRepair] SetBlocksRPC batch failed: " + ex.Message);
            }
            batch.Clear();
        }

        public string BuildSummary()
        {
            long total = damagedFixed + missingFixed + downgradeFixed + replacedFixed;
            List<string> parts = new List<string>();
            if (damagedFixed > 0) parts.Add("受损修复 " + damagedFixed);
            if (missingFixed > 0) parts.Add("缺失补回 " + missingFixed);
            if (downgradeFixed > 0) parts.Add("降级复原 " + downgradeFixed);
            if (replacedFixed > 0) parts.Add("替换/子块恢复 " + replacedFixed);
            string s = (DryRun ? "扫描完成：" : "修复完成：") + PrefabName
                + "，" + (DryRun ? "预计处理 " : "共处理 ") + total + " 格"
                + (parts.Count > 0 ? "（" + string.Join("，", parts.ToArray()) + "）" : "，房屋完好无损");
            List<string> skips = new List<string>();
            if (matchedOk > 0) skips.Add("原本完好 " + matchedOk);
            if (keptUpgrades > 0) skips.Add("玩家改造保留 " + keptUpgrades);
            if (protectedSkipped > 0) skips.Add("保护跳过 " + protectedSkipped);
            if (unloadedSkipped > 0) skips.Add("未加载区块 " + unloadedSkipped + " 格（走近再修）");
            if (batchErrors > 0) skips.Add("写入异常批次 " + batchErrors);
            if (skips.Count > 0) s += "；" + string.Join("；", skips.ToArray());
            return s;
        }
    }

    public class RepairRunner : MonoBehaviour
    {
        private void Update()
        {
            try
            {
                GameManager gm = GameManager.Instance;
                if (gm != null && gm.World != null) HouseEngine.TickJobs(gm.World);
            }
            catch (Exception ex)
            {
                Log.Warning("[PoiHouseRepair] Runner error: " + ex.Message);
            }
        }
    }

    // =====================================================================
    //  Hotkey dialog (client side): F8, then click or press 1-4.
    // =====================================================================
    public class HouseDialog : MonoBehaviour
    {
        private bool open;
        private string statusLine = "";

        private void Update()
        {
            try { Tick(); }
            catch (Exception ex) { Log.Warning("[PoiHouseRepair] Dialog error: " + ex.Message); }
        }

        private void Tick()
        {
            if (!Settings.Current.HotkeyEnabled || GameManager.IsDedicatedServer) return;
            GameManager gm = GameManager.Instance;
            if (gm == null || gm.World == null || gm.gameStateManager == null ||
                !gm.gameStateManager.IsGameStarted())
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
                if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(Settings.Current.Hotkey)) { Close(); return; }
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1)) Choose(1);
                else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2)) Choose(2);
                else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3)) Choose(3);
                else if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4)) Choose(4);
                return;
            }
            if (Input.GetKeyDown(Settings.Current.Hotkey) && !IsUiBlocking())
            {
                open = true;
                statusLine = HouseEngine.IsServerSide(gm.World)
                    ? HouseEngine.Status(gm.World, player.entityId)
                    : "选择操作后将发送给服务器执行（需要管理员权限）。";
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
        }

        private static bool IsUiBlocking()
        {
            try
            {
                LocalPlayerUI ui = LocalPlayerUI.primaryUI;
                if (ui == null || ui.windowManager == null) return true;
                return ui.windowManager.IsModalWindowOpen()
                    || ui.windowManager.IsWindowOpen(XUiC_Chat.ID)
                    || ui.windowManager.IsWindowOpen(XUiC_InGameMenuWindow.ID);
            }
            catch { return true; }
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
            if (gm == null || gm.World == null) { Close(); return; }
            EntityPlayerLocal player = gm.World.GetPrimaryPlayer();
            if (choice == 4 && HouseEngine.IsServerSide(gm.World) && player != null)
            {
                statusLine = HouseEngine.Status(gm.World, player.entityId);
                return;
            }
            string cmd;
            switch (choice)
            {
                case 1: cmd = "/house select"; break;
                case 2: cmd = "/house scan"; break;
                case 3: cmd = "/house fix"; break;
                default: cmd = "/house status"; break;
            }
            Close();
            Dispatch(gm, cmd);
        }

        private static void Dispatch(GameManager gm, string cmd)
        {
            EntityPlayerLocal player = gm.World.GetPrimaryPlayer();
            if (player == null) return;
            ConnectionManager cm = SingletonMonoBehaviour<ConnectionManager>.Instance;
            if (cm != null && cm.IsServer)
            {
                HouseEngine.HandleChatCommand(null, player.entityId, cmd);
            }
            else
            {
                gm.ChatMessageServer(null, EChatType.Global, player.entityId, cmd, null, EMessageSender.None);
            }
        }

        private void OnGUI()
        {
            if (!open) return;
            try { Draw(); } catch { }
        }

        private void Draw()
        {
            float w = 460f, h = 380f;
            float x = (Screen.width - w) * 0.5f;
            float y = (Screen.height - h) * 0.5f;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = new Color(0.05f, 0.08f, 0.05f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
            GUI.color = new Color(0.35f, 0.7f, 0.35f, 1f);
            GUI.DrawTexture(new Rect(x, y, w, 3f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUIStyle title = new GUIStyle(GUI.skin.label)
            {
                fontSize = 24,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.65f, 0.95f, 0.65f) }
            };
            GUI.Label(new Rect(x, y + 14f, w, 36f), "系 统 房 修 复", title);

            GUIStyle status = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true,
                normal = { textColor = new Color(0.9f, 0.9f, 0.85f) }
            };
            GUI.Label(new Rect(x + 24f, y + 54f, w - 48f, 44f), statusLine, status);

            GUIStyle button = new GUIStyle(GUI.skin.button) { fontSize = 18, alignment = TextAnchor.MiddleCenter };
            float bw = w - 80f, bx = x + 40f, by = y + 108f;
            if (GUI.Button(new Rect(bx, by, bw, 46f), "1. 选择当前房屋", button)) Choose(1);
            if (GUI.Button(new Rect(bx, by + 56f, bw, 46f), "2. 扫描破损", button)) Choose(2);
            if (GUI.Button(new Rect(bx, by + 112f, bw, 46f), "3. 修复房屋", button)) Choose(3);
            if (GUI.Button(new Rect(bx, by + 168f, bw, 46f), "4. 查看状态", button)) Choose(4);

            GUIStyle hint = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.7f, 0.7f, 0.7f) }
            };
            GUI.Label(new Rect(x, y + h - 30f, w, 22f), "点击按钮或按数字键 1-4 选择，Esc 关闭", hint);
        }
    }

    // Console: houserepair select|scan|fix|status (acts for the local player)
    public class ConsoleCmdHouseRepair : ConsoleCmdAbstract
    {
        public override string[] getCommands() { return new string[] { "houserepair" }; }
        public override string getDescription() { return "选择并修复破损的系统房（V3.5 b16）。"; }
        public override string getHelp() { return "houserepair select | scan | fix | status"; }
        public override int DefaultPermissionLevel { get { return 0; } }
        public override bool IsExecuteOnClient { get { return false; } }

        public override void Execute(List<string> _params, CommandSenderInfo _senderInfo)
        {
            GameManager gm = GameManager.Instance;
            World world = gm != null ? gm.World : null;
            if (!HouseEngine.IsServerSide(world))
            {
                Output("houserepair 必须在服务器端执行（单人游戏内可直接使用）。");
                return;
            }
            EntityPlayerLocal player = world.GetPrimaryPlayer();
            int entityId = player != null ? player.entityId : -1;
            string sub = _params.Count > 0 ? _params[0].ToLowerInvariant() : "status";
            switch (sub)
            {
                case "select": Output(HouseEngine.Select(world, entityId)); break;
                case "scan": Output(HouseEngine.Enqueue(world, entityId, true)); break;
                case "fix": Output(HouseEngine.Enqueue(world, entityId, false)); break;
                default: Output(HouseEngine.Status(world, entityId)); break;
            }
        }

        private static void Output(string line)
        {
            try { SingletonMonoBehaviour<SdtdConsole>.Instance.Output(line); } catch { }
            Log.Out("[PoiHouseRepair] " + line);
        }
    }
}
