using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using GTA;
using GTA.Math;
using GTA.Native;

namespace CustomVrControls
{
    [ScriptAttributes(Author = "GTAVXR Helper")]
    public class VrInputFix : Script
    {
        private int _nextModuleCheckTick;
        private int _phoneScriptHash;
        private bool _prevA;
        private bool _prevX;
        private int _contextFrames;
        private int _jumpWaitFrames;
        private int _saveDelayFrames;
        private int _saveWatchDeadlineTick;
        private int _nextSaveCheckTick;
        private Dictionary<string, long> _saveBaseline;

        private readonly VrTracerAndAmmoManager _tracers = new VrTracerAndAmmoManager();
        private readonly VrMaxLoadoutManager _loadout = new VrMaxLoadoutManager();

        public VrInputFix()
        {
            VrRussianMenuPatch.Initialize();
            _tracers.Initialize();
            _nextModuleCheckTick = Environment.TickCount + 1000;
            Tick += OnTick;
            Aborted += OnAborted;
        }

        private void OnAborted(object sender, EventArgs e)
        {
            _tracers.Cleanup();
        }

        private void OnTick(object sender, EventArgs e)
        {
            int tickNow = Environment.TickCount;
            if (tickNow - _nextModuleCheckTick >= 0)
            {
                _nextModuleCheckTick = tickNow + 1000;
                VrRussianMenuPatch.CheckDynamicModules();
                _tracers.SyncTrainerLabel();
            }

            try
            {
                int ped = Function.Call<int>(Hash.PLAYER_PED_ID);
                if (ped == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, ped))
                    return;

                UpdateCityPopulationDensity();
                UpdateTrainerSaveGame(tickNow);
                _tracers.Update(ped, tickNow);
                _loadout.Update(ped, tickNow);
                UpdateControllerInputFixes(ped);
            }
            catch { }
        }

        private static void UpdateCityPopulationDensity()
        {
            int playerId = Function.Call<int>(Hash.PLAYER_ID);
            int wanted = Function.Call<int>(Hash.GET_PLAYER_WANTED_LEVEL, playerId);
            if (wanted >= 5)
            {
                // During 5-7 star military tank warzones, scale down civilian traffic so 120Hz VR never lags!
                VrRussianMenuPatch.SetNativeVrDensity(30, 30);
            }
            else
            {
                // Lively, well-populated streets & sidewalks across Los Santos!
                VrRussianMenuPatch.SetNativeVrDensity(175, 165);
                Function.Call(Hash.SET_PED_DENSITY_MULTIPLIER_THIS_FRAME, 1.75f);
                Function.Call(Hash.SET_SCENARIO_PED_DENSITY_MULTIPLIER_THIS_FRAME, 1.75f, 1.75f);
                Function.Call(Hash.SET_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 1.65f);
                Function.Call(Hash.SET_RANDOM_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 1.65f);
                Function.Call(Hash.SET_PARKED_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 1.55f);
            }
        }

        private void UpdateTrainerSaveGame(int tickNow)
        {
            if (VrRussianMenuPatch.ConsumeSaveRequest())
            {
                _saveDelayFrames = 4;
            }

            if (_saveDelayFrames > 0)
            {
                _saveDelayFrames--;
                if (_saveDelayFrames == 0)
                {
                    bool onMission = Function.Call<bool>(Hash.GET_MISSION_FLAG);
                    if (onMission)
                    {
                        ShowHudNotification("~o~Сохранение недоступно во время активного задания. Завершите миссию и попробуйте снова.");
                    }
                    else
                    {
                        _saveBaseline = CaptureSaveSnapshot();
                        Function.Call(Hash.SET_SAVE_MENU_ACTIVE, true);
                        _saveWatchDeadlineTick = tickNow + 90000;
                        _nextSaveCheckTick = tickNow + 800;
                        ShowHudNotification("~g~Выберите слот для сохранения игры.");
                    }
                }
            }
            else if (_saveWatchDeadlineTick != 0)
            {
                if (tickNow - _saveWatchDeadlineTick >= 0)
                {
                    _saveWatchDeadlineTick = 0;
                    _saveBaseline = null;
                }
                else if (tickNow - _nextSaveCheckTick >= 0)
                {
                    _nextSaveCheckTick = tickNow + 800;
                    if (CheckAndSyncNewSaveFile())
                    {
                        _saveWatchDeadlineTick = 0;
                        _saveBaseline = null;
                        ShowHudNotification("~g~Игра успешно сохранена в профиль GTAVXR!");
                    }
                }
            }
        }

        internal static void ShowHudNotification(string msg)
        {
            try
            {
                Function.Call(Hash.BEGIN_TEXT_COMMAND_THEFEED_POST, "STRING");
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, msg);
                Function.Call(Hash.END_TEXT_COMMAND_THEFEED_POST_TICKER, false, true);
            }
            catch { }
        }

        internal static string GetGtaDocsDir()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs)) return null;
            return Path.Combine(docs, "Rockstar Games", "GTA V");
        }

        private static Dictionary<string, long> CaptureSaveSnapshot()
        {
            Dictionary<string, long> map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string root = GetGtaDocsDir();
                if (root == null || !Directory.Exists(root)) return map;
                foreach (string f in Directory.GetFiles(root, "SGTA500*", SearchOption.AllDirectories))
                {
                    if (f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                    FileInfo fi = new FileInfo(f);
                    if (fi.Exists) map[f] = fi.LastWriteTimeUtc.Ticks;
                }
            }
            catch { }
            return map;
        }

        private bool CheckAndSyncNewSaveFile()
        {
            try
            {
                string root = GetGtaDocsDir();
                if (root == null || !Directory.Exists(root)) return false;

                string newestFile = null;
                long newestTicks = 0;

                foreach (string f in Directory.GetFiles(root, "SGTA500*", SearchOption.AllDirectories))
                {
                    if (f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                    FileInfo fi = new FileInfo(f);
                    if (!fi.Exists || fi.Length < 65536) continue;

                    long prevTicks;
                    bool isChanged = (_saveBaseline == null) ||
                                     !_saveBaseline.TryGetValue(f, out prevTicks) ||
                                     (fi.LastWriteTimeUtc.Ticks > prevTicks);
                    if (isChanged && fi.LastWriteTimeUtc.Ticks > newestTicks)
                    {
                        newestTicks = fi.LastWriteTimeUtc.Ticks;
                        newestFile = f;
                    }
                }

                if (newestFile != null)
                {
                    string defDir = Path.Combine(root, "Default");
                    if (Directory.Exists(defDir))
                    {
                        string fileName = Path.GetFileName(newestFile);
                        string defTarget = Path.Combine(defDir, fileName);
                        if (!string.Equals(Path.GetFullPath(newestFile), Path.GetFullPath(defTarget), StringComparison.OrdinalIgnoreCase))
                        {
                            File.Copy(newestFile, defTarget, true);
                        }
                    }
                    return true;
                }
            }
            catch { }
            return false;
        }

        private void UpdateControllerInputFixes(int ped)
        {
            bool padA, padB, padX, padY;
            int rawRT;
            if (!VrRussianMenuPatch.ReadRawControllerState(out padA, out padB, out padX, out padY, out rawRT))
                return;

            bool justA = padA && !_prevA;
            bool justX = padX && !_prevX;
            _prevA = padA;
            _prevX = padX;

            if (Function.Call<bool>(Hash.IS_PAUSE_MENU_ACTIVE) ||
                VrRussianMenuPatch.IsTrainerMenuOpen() ||
                Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, ped, true) ||
                Function.Call<bool>(Hash.IS_PED_IN_ANY_VEHICLE, ped, true))
            {
                _contextFrames = 0;
                _jumpWaitFrames = 0;
                return;
            }

            if (_phoneScriptHash == 0)
                _phoneScriptHash = Function.Call<int>(Hash.GET_HASH_KEY, "cellphone_flashhand");

            bool phoneOpen = _phoneScriptHash != 0 &&
                Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, _phoneScriptHash) > 0;
            bool wheelOpen = Function.Call<bool>(Hash.IS_HUD_COMPONENT_ACTIVE, 19);
            if (phoneOpen || wheelOpen)
            {
                _contextFrames = 0;
                _jumpWaitFrames = 0;
                return;
            }

            bool moveEnabled = Function.Call<bool>(Hash.IS_CONTROL_ENABLED, 0, 30);
            bool gpCam = Function.Call<bool>(Hash.IS_GAMEPLAY_CAM_RENDERING);
            if (!moveEnabled || !gpCam)
            {
                _contextFrames = 0;
                _jumpWaitFrames = 0;
                return;
            }

            float speed = Function.Call<float>(Hash.GET_ENTITY_SPEED, ped);

            if (justA && speed < 2.6f && Function.Call<bool>(Hash.IS_HELP_MESSAGE_BEING_DISPLAYED))
            {
                _contextFrames = 3;
            }

            if (_contextFrames > 0)
            {
                _contextFrames--;
                Function.Call(Hash.SET_CONTROL_VALUE_NEXT_FRAME, 0, 51, 1.0f);
                Function.Call(Hash.SET_CONTROL_VALUE_NEXT_FRAME, 0, 46, 1.0f);
            }
            else if (padA && speed >= 0.4f)
            {
                Function.Call(Hash.SET_CONTROL_VALUE_NEXT_FRAME, 0, 21, 1.0f);
            }

            if (padY && Function.Call<bool>(Hash.IS_CONTROL_ENABLED, 0, 23))
            {
                Function.Call(Hash.SET_CONTROL_VALUE_NEXT_FRAME, 0, 23, 1.0f);
            }

            // Left Quest 3 Joystick Bottom Button (X) -> Guaranteed Jump / Climb on foot (works even with two-handed weapons!)
            if (padX)
            {
                if (!padB)
                    Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 45, true);
                Function.Call(Hash.ENABLE_CONTROL_ACTION, 0, 22, true);
                Function.Call(Hash.SET_CONTROL_VALUE_NEXT_FRAME, 0, 22, 1.0f);
            }

            if (justX)
            {
                _jumpWaitFrames = 2;
            }
            else if (_jumpWaitFrames > 0)
            {
                _jumpWaitFrames--;
                if (_jumpWaitFrames == 0)
                {
                    bool alreadyInAction =
                        Function.Call<bool>(Hash.IS_PED_JUMPING, ped) ||
                        Function.Call<bool>(Hash.IS_PED_CLIMBING, ped) ||
                        Function.Call<bool>(Hash.IS_PED_VAULTING, ped) ||
                        Function.Call<bool>(Hash.IS_PED_FALLING, ped) ||
                        Function.Call<bool>(Hash.IS_PED_RAGDOLL, ped) ||
                        Function.Call<bool>(Hash.IS_PED_IN_PARACHUTE_FREE_FALL, ped);

                    if (!alreadyInAction)
                    {
                        Function.Call(Hash.TASK_JUMP, ped, true, false, false);
                    }
                }
            }
        }
    }

    public static class VrRussianMenuPatch
    {
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_FREE = 0x10000;
        private const uint PAGE_READONLY = 0x02;
        private const uint PAGE_READWRITE = 0x04;
        private const uint PAGE_EXECUTE_READ = 0x20;
        private const uint PAGE_EXECUTE_READWRITE = 0x40;

        // Exact RVAs inside GTAVXR_SourceBaseline.exe (v1.0.5)
        private const uint MAP_CALL_PRE_RVA = 0x00FD52Eu;
        private const uint MAP_CALL_RVA = 0x00FD533u;
        private const uint MAP_FN_RVA = 0x01C431Cu;
        private const uint GPAD_MOVSD_RVA = 0x00FD540u;

        // Exact RVAs inside gtavxr_trainer.dll (v1.0.5)
        private const uint TR_LEA_ENABLED_RVA = 0x06E3FBu;
        private const uint TR_LEA_ACTIVADO_RVA = 0x06E41Au;
        private const uint TR_GLOBE_COLORS_RVA = 0x06E445u;

        // Trainer MAINMENU ("Сохранить игру" button hook RVAs in gtavxr_trainer.dll v1.0.5)
        private const uint TR_MAIN_PRE_RVA = 0x013B35u;
        private const uint TR_MAIN_CALL_RVA = 0x013B3Du;
        private const uint TR_STR_CTOR_RVA = 0x029700u;
        private const uint TR_STR_DTOR_RVA = 0x02CE10u;
        private const uint TR_MENU_OPTION_RVA = 0x0490B0u;
        private const uint TR_MENU_SHOWTIP_RVA = 0x054680u;
        private const uint TR_MENU_ISPRESSED_RVA = 0x057E90u;

        // Trainer WEAPON ATTACHMENTS ("Цвет трассеров" right under "Магазин с трассерами" / Tracer Rounds in gtavxr_trainer.dll v1.0.5)
        private const uint TR_ATTACH_ITEM_PRE_RVA = 0x062637u;
        private const uint TR_ATTACH_ITEM_CALL_RVA = 0x06263Fu;
        private const uint TR_ATTACH_END_PRE_RVA = 0x0626DCu;
        private const uint TR_ATTACH_END_CALL_RVA = 0x0626E4u;

        // Static .rdata Weapon Categories & Weapon Hash->Name pointer tables inside gtavxr_trainer.dll (ZERO code hooks!)
        private const uint TR_WEAP_CATS_RVA = 0x126250u;
        private const uint TR_WEAP_NAMES_RVA = 0x12E240u;
        private const int TR_WEAP_NAMES_COUNT = 116;

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public UIntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr VirtualQuery(IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, UIntPtr dwLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushInstructionCache(IntPtr hProcess, IntPtr lpBaseAddress, UIntPtr dwSize);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        private sealed class SlotOverride
        {
            public uint SlotRva;
            public uint ExpectedTargetRva;
            public bool IsWide;
            public byte[] RuBytes;
        }

        private sealed class StrTarget
        {
            public uint TargetRva;
            public byte[] OrigBytes;
            public byte[] RuBytes;
            public uint[] PtrSlots;
            public uint[] LeaInstrs;
        }

        private sealed class PoolCursor
        {
            public IntPtr BasePtr;
            public int Capacity;
            public int Offset;

            public IntPtr Write(byte[] data, bool wide)
            {
                if (wide && (Offset & 1) != 0)
                {
                    Marshal.WriteByte(BasePtr, Offset, 0);
                    Offset++;
                }
                int term = wide ? 2 : 1;
                if (Offset + data.Length + term > Capacity)
                    return IntPtr.Zero;
                IntPtr dst = new IntPtr(BasePtr.ToInt64() + Offset);
                Marshal.Copy(data, 0, dst, data.Length);
                for (int i = 0; i < term; i++)
                    Marshal.WriteByte(dst, data.Length + i, 0);
                Offset += data.Length + term;
                return dst;
            }
        }

        private static bool _initialized;
        private static bool _exePatched;
        private static bool _oxrPatched;
        private static IntPtr _exeBaseCached;
        private static IntPtr _gPadAddr;
        private static IntPtr _rawPadStateAddr;
        private static IntPtr _lastTrainerBase;
        private static IntPtr _trainerTestSlot;
        private static IntPtr _trainerTestExpected;
        private static IntPtr _trainerSaveFlagAddr;
        private static IntPtr _trainerTracerStateAddr;
        private static IntPtr[] _trainerTracerColorStrPtrs;
        private static int _pendingTracerColorIdx;

        // Exact globals in GTAVXR_SourceBaseline.exe v1.0.5 for mods_traffic166 & mods_peds166
        private const uint EXE_MODS_TRAFFIC_RVA = 0x27B2B2Cu;
        private const uint EXE_MODS_PEDS_RVA    = 0x27B2B30u;

        public static bool ReadRawControllerState(out bool padA, out bool padB, out bool padX, out bool padY, out int rawRT)
        {
            padA = false; padB = false; padX = false; padY = false; rawRT = 0;
            IntPtr raw = _rawPadStateAddr;
            if (raw != IntPtr.Zero)
            {
                padA  = Marshal.ReadInt32(raw, 0x10) != 0;
                padB  = Marshal.ReadInt32(raw, 0x14) != 0;
                padX  = Marshal.ReadInt32(raw, 0x18) != 0;
                padY  = Marshal.ReadInt32(raw, 0x1C) != 0;
                rawRT = Marshal.ReadInt32(raw, 0x20);
                return true;
            }
            IntPtr gp = _gPadAddr;
            if (gp != IntPtr.Zero)
            {
                padA  = Marshal.ReadInt32(gp, 0x20) != 0;
                padB  = Marshal.ReadInt32(gp, 0x24) != 0;
                padX  = Marshal.ReadInt32(gp, 0x28) != 0;
                padY  = Marshal.ReadInt32(gp, 0x2C) != 0;
                rawRT = Marshal.ReadInt32(gp, 0x14);
                return true;
            }
            return false;
        }

        public static bool IsTrainerMenuOpen()
        {
            try
            {
                IntPtr saveBlock = _trainerSaveFlagAddr;
                if (saveBlock != IntPtr.Zero)
                {
                    IntPtr menuPtr = Marshal.ReadIntPtr(saveBlock, 8);
                    if (menuPtr != IntPtr.Zero)
                        return Marshal.ReadByte(menuPtr, 0x18) != 0;
                }
            }
            catch { }
            return false;
        }

        public static void SetNativeVrDensity(int pedsPercent, int trafficPercent)
        {
            IntPtr eb = _exeBaseCached;
            if (eb == IntPtr.Zero) return;
            try
            {
                IntPtr tAddr = new IntPtr(eb.ToInt64() + EXE_MODS_TRAFFIC_RVA);
                IntPtr pAddr = new IntPtr(eb.ToInt64() + EXE_MODS_PEDS_RVA);
                int curT = Marshal.ReadInt32(tAddr);
                int curP = Marshal.ReadInt32(pAddr);
                if (curT >= 0 && curT <= 300 && curT != trafficPercent)
                    Marshal.WriteInt32(tAddr, trafficPercent);
                if (curP >= 0 && curP <= 300 && curP != pedsPercent)
                    Marshal.WriteInt32(pAddr, pedsPercent);
            }
            catch { }
        }

        private static List<SlotOverride> _exeSlots;
        private static List<StrTarget> _exeTargets;
        private static List<StrTarget> _oxrTargets;
        private static Dictionary<string, IntPtr> _vrFallbackMap;
        private static Dictionary<string, IntPtr> _trainerMap;
        private static Dictionary<uint, IntPtr> _ruWeaponHashNames;
        private static IntPtr[] _ruCategoryPtrs;
        private static readonly List<IntPtr> _pinnedPools = new List<IntPtr>();

        public static IntPtr GPadAddress { get { return _gPadAddr; } }

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                InitRussianWeaponCatalog();
                using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("CustomVrControls.ru_patch.bin"))
                {
                    if (res != null)
                        LoadFromStream(res);
                }
                CheckDynamicModules();
            }
            catch { }
        }

        private static void InitRussianWeaponCatalog()
        {
            IntPtr catMem = Marshal.AllocHGlobal(32768);
            _pinnedPools.Add(catMem);
            PoolCursor pool = new PoolCursor { BasePtr = catMem, Capacity = 32768, Offset = 0 };

            string[] cats = new string[]
            {
                "Ближний бой",          // Melee
                "Пистолеты",            // Pistols
                "Пистолеты-пулемёты",   // Submachine Guns
                "Пулемёты",             // Machine Guns
                "Штурмовые винтовки",   // Assault Rifles
                "Дробовики",            // Shotguns
                "Снайперские винтовки", // Sniper Rifles
                "Тяжёлое оружие",       // Heavy Weapons
                "Метательное оружие",   // Throwable Weapons
                "Доп. оружие"           // Add-on Weapons
            };
            _ruCategoryPtrs = new IntPtr[cats.Length];
            for (int i = 0; i < cats.Length; i++)
                _ruCategoryPtrs[i] = pool.Write(Encoding.UTF8.GetBytes(cats[i]), false);

            KeyValuePair<uint, string>[] weaps = new KeyValuePair<uint, string>[]
            {
                new KeyValuePair<uint, string>(0x03BF5575u, "Снежкомёт"),
                new KeyValuePair<uint, string>(0x05A96BA4u, "Боевой дробовик"),
                new KeyValuePair<uint, string>(0x05FC3C11u, "Снайперская винтовка"),
                new KeyValuePair<uint, string>(0x060EC506u, "Огнетушитель"),
                new KeyValuePair<uint, string>(0x0781FE4Au, "Укороченный гранатомёт"),
                new KeyValuePair<uint, string>(0x0787F0BBu, "Снежок"),
                new KeyValuePair<uint, string>(0x083839C4u, "Винтажный пистолет"),
                new KeyValuePair<uint, string>(0x08D4BE52u, "Пума"),
                new KeyValuePair<uint, string>(0x0A3D4D34u, "ПП с глушителем (БОС)"),
                new KeyValuePair<uint, string>(0x0A914799u, "Тяжёлая снайп. винтовка Mk II"),
                new KeyValuePair<uint, string>(0x0C472FE2u, "Тяжёлая снайп. винтовка"),
                new KeyValuePair<uint, string>(0x12E82D3Du, "Дробовик-автомат"),
                new KeyValuePair<uint, string>(0x13532244u, "Микро-ПП"),
                new KeyValuePair<uint, string>(0x14E5AFD5u, "Тактический ПП"),
                new KeyValuePair<uint, string>(0x184140A1u, "Канистра с удобрениями"),
                new KeyValuePair<uint, string>(0x19044EE0u, "Разводной ключ"),
                new KeyValuePair<uint, string>(0x1B06D571u, "Пистолет"),
                new KeyValuePair<uint, string>(0x1BC4FDB9u, "Пистолет WM 29"),
                new KeyValuePair<uint, string>(0x1CF5FA48u, "Хакерское устройство"),
                new KeyValuePair<uint, string>(0x1D073A89u, "Помповый дробовик"),
                new KeyValuePair<uint, string>(0x22D8FE39u, "Автомат. пистолет (Glock 18C)"),
                new KeyValuePair<uint, string>(0x23C9F95Cu, "Мяч"),
                new KeyValuePair<uint, string>(0x24B17070u, "Коктейль Молотова"),
                new KeyValuePair<uint, string>(0x2B5EF5ECu, "Керамический пистолет"),
                new KeyValuePair<uint, string>(0x2BE6766Bu, "ПП"),
                new KeyValuePair<uint, string>(0x2C3731D9u, "Бомба-липучка"),
                new KeyValuePair<uint, string>(0x34A67B97u, "Канистра"),
                new KeyValuePair<uint, string>(0x3656C8C1u, "Электрошокер"),
                new KeyValuePair<uint, string>(0x3813FC08u, "Каменный топор"),
                new KeyValuePair<uint, string>(0x394F415Cu, "Штурмовая винтовка Mk II"),
                new KeyValuePair<uint, string>(0x3AABBBAAu, "Тяжёлый дробовик"),
                new KeyValuePair<uint, string>(0x42BF8A85u, "Миниган"),
                new KeyValuePair<uint, string>(0x440E4788u, "Клюшка для гольфа"),
                new KeyValuePair<uint, string>(0x45CD9CF3u, "Электрошокер (сети)"),
                new KeyValuePair<uint, string>(0x476BF155u, "Лазерный автомат"),
                new KeyValuePair<uint, string>(0x47757124u, "Сигнальный пистолет"),
                new KeyValuePair<uint, string>(0x497FACC3u, "Сигнальная шашка"),
                new KeyValuePair<uint, string>(0x4E875F73u, "Молоток"),
                new KeyValuePair<uint, string>(0x555AF99Au, "Помповый дробовик Mk II"),
                new KeyValuePair<uint, string>(0x57A4368Cu, "Пистолет Казённый (Perico)"),
                new KeyValuePair<uint, string>(0x5EF9FEC4u, "Боевой пистолет"),
                new KeyValuePair<uint, string>(0x61012683u, "ПП Гузенберга"),
                new KeyValuePair<uint, string>(0x624FE830u, "Укороченная винтовка"),
                new KeyValuePair<uint, string>(0x63AB0442u, "Самонав. ракетница"),
                new KeyValuePair<uint, string>(0x6589186Au, "Карамельная трость"),
                new KeyValuePair<uint, string>(0x678B81B1u, "Полицейская дубинка"),
                new KeyValuePair<uint, string>(0x6A6C02E0u, "Высокоточная винтовка Mk II"),
                new KeyValuePair<uint, string>(0x6D544C99u, "Рельсотрон"),
                new KeyValuePair<uint, string>(0x6E7DDDECu, "Прецизионная винтовка"),
                new KeyValuePair<uint, string>(0x72B66B11u, "Боевая винтовка"),
                new KeyValuePair<uint, string>(0x7846A318u, "Обрез"),
                new KeyValuePair<uint, string>(0x78A97CD0u, "ПП Mk II"),
                new KeyValuePair<uint, string>(0x7F229F94u, "Винтовка «Булл-пап»"),
                new KeyValuePair<uint, string>(0x7F7497E5u, "Пиротехника"),
                new KeyValuePair<uint, string>(0x7FD62962u, "Боевой пулемёт"),
                new KeyValuePair<uint, string>(0x83BF0278u, "Автомат («Карабин»)"),
                new KeyValuePair<uint, string>(0x84BD7BFDu, "Монтировка"),
                new KeyValuePair<uint, string>(0x84D6FAFDu, "Винтовка «Булл-пап» Mk II"),
                new KeyValuePair<uint, string>(0x88374054u, "Карманный пистолет Mk II"),
                new KeyValuePair<uint, string>(0x8BB05FD7u, "Фонарик"),
                new KeyValuePair<uint, string>(0x8DBEA147u, "Эль Стриклер (AUG A3)"),
                new KeyValuePair<uint, string>(0x917F6C8Cu, "Флотский револьвер"),
                new KeyValuePair<uint, string>(0x92A27487u, "Старинный кинжал"),
                new KeyValuePair<uint, string>(0x93E220BDu, "Граната"),
                new KeyValuePair<uint, string>(0x94117305u, "Бильярдный кий"),
                new KeyValuePair<uint, string>(0x958A4A8Fu, "Бейсбольная бита"),
                new KeyValuePair<uint, string>(0x969C3D67u, "Особый карабин Mk II"),
                new KeyValuePair<uint, string>(0x97EA20B8u, "Самовзводный револьвер"),
                new KeyValuePair<uint, string>(0x99AEEB3Bu, "Пистолет .50"),
                new KeyValuePair<uint, string>(0x99B507EAu, "Нож"),
                new KeyValuePair<uint, string>(0x9D07F764u, "Пулемёт"),
                new KeyValuePair<uint, string>(0x9D1F17E6u, "Военная винтовка"),
                new KeyValuePair<uint, string>(0x9D61E50Fu, "Дробовик «Булл-пап»"),
                new KeyValuePair<uint, string>(0xA0973D5Eu, "Усыпляющий газ"),
                new KeyValuePair<uint, string>(0xA2719263u, "Без оружия"),
                new KeyValuePair<uint, string>(0xA284510Bu, "Гранатомёт"),
                new KeyValuePair<uint, string>(0xA720365Cu, "Ночное видение"),
                new KeyValuePair<uint, string>(0xA89CB99Eu, "Мушкет"),
                new KeyValuePair<uint, string>(0xAB564B93u, "Неконтактная мина"),
                new KeyValuePair<uint, string>(0xAF113F99u, "Усовершенствованная винтовка"),
                new KeyValuePair<uint, string>(0xAF3696A1u, "Up-n-Atomizer (лучевой)"),
                new KeyValuePair<uint, string>(0xB1CA77B1u, "РПГ"),
                new KeyValuePair<uint, string>(0xB62D1F67u, "Лазерный миниган"),
                new KeyValuePair<uint, string>(0xBA45E8B8u, "Самодельная бомба"),
                new KeyValuePair<uint, string>(0xBA536372u, "Опасная канистра"),
                new KeyValuePair<uint, string>(0xBD248B55u, "Мини-ПП"),
                new KeyValuePair<uint, string>(0xBFD21232u, "Карманный пистолет"),
                new KeyValuePair<uint, string>(0xBFE256D4u, "Пистолет Mk II"),
                new KeyValuePair<uint, string>(0xBFEFFF6Du, "Штурмовая винтовка"),
                new KeyValuePair<uint, string>(0xC0A3098Du, "Особый карабин"),
                new KeyValuePair<uint, string>(0xC1B3C3D1u, "Тяжёлый револьвер"),
                new KeyValuePair<uint, string>(0xC734385Au, "Высокоточная винтовка"),
                new KeyValuePair<uint, string>(0xC78D71B4u, "Тяжёлая винтовка"),
                new KeyValuePair<uint, string>(0xCB96392Fu, "Тяжёлый револьвер Mk II"),
                new KeyValuePair<uint, string>(0xCD274149u, "Боевой топор"),
                new KeyValuePair<uint, string>(0xD1D5F52Bu, "Тактическая винтовка"),
                new KeyValuePair<uint, string>(0xD205520Eu, "Тяжёлый пистолет"),
                new KeyValuePair<uint, string>(0xD8DF3C3Cu, "Кастет"),
                new KeyValuePair<uint, string>(0xDAC00025u, "Электродубинка"),
                new KeyValuePair<uint, string>(0xDB1AA450u, "Малый ПП"),
                new KeyValuePair<uint, string>(0xDB26713Au, "ЭМИ-гранатомёт"),
                new KeyValuePair<uint, string>(0xDBA2E809u, "Металлоискатель"),
                new KeyValuePair<uint, string>(0xDBBD7280u, "Боевой пулемёт Mk II"),
                new KeyValuePair<uint, string>(0xDC4DB296u, "Дуэльный пистолет"),
                new KeyValuePair<uint, string>(0xDD5DF8D9u, "Мачете"),
                new KeyValuePair<uint, string>(0xDFE37640u, "Выкидной нож"),
                new KeyValuePair<uint, string>(0xE284C527u, "Штурмовой дробовик"),
                new KeyValuePair<uint, string>(0xEF951FBBu, "Двуствольный обрез"),
                new KeyValuePair<uint, string>(0xEFE7E2DFu, "Штурмовой ПП"),
                new KeyValuePair<uint, string>(0xF7F1E25Eu, "Свёрток с кислотой"),
                new KeyValuePair<uint, string>(0xF9DCBF2Du, "Топорик"),
                new KeyValuePair<uint, string>(0xF9E6AA4Bu, "Разбитая бутылка"),
                new KeyValuePair<uint, string>(0xF9FBAEBEu, "Животное"),
                new KeyValuePair<uint, string>(0xFAD1F1C9u, "Автомат («Карабин») Mk II"),
                new KeyValuePair<uint, string>(0xFBAB5776u, "Парашют"),
                new KeyValuePair<uint, string>(0xFDBC8A50u, "Слезоточивый газ"),
                new KeyValuePair<uint, string>(0xFEA23564u, "Рельсотрон XM3")
            };

            _ruWeaponHashNames = new Dictionary<uint, IntPtr>(weaps.Length);
            for (int i = 0; i < weaps.Length; i++)
            {
                IntPtr p = pool.Write(Encoding.UTF8.GetBytes(weaps[i].Value), false);
                if (p != IntPtr.Zero)
                    _ruWeaponHashNames[weaps[i].Key] = p;
            }
        }

        public static void LoadFromStream(Stream rawStream)
        {
            using (GZipStream gz = new GZipStream(rawStream, CompressionMode.Decompress))
            using (BinaryReader br = new BinaryReader(gz))
            {
                uint magic = br.ReadUInt32();
                uint ver = br.ReadUInt32();
                if (magic != 0x52555652u || ver != 1u) return;

                int slotCount = br.ReadInt32();
                _exeSlots = new List<SlotOverride>(slotCount);
                for (int i = 0; i < slotCount; i++)
                {
                    uint sRva = br.ReadUInt32();
                    uint tRva = br.ReadUInt32();
                    bool wide = br.ReadBoolean();
                    int len = br.ReadUInt16();
                    byte[] b = br.ReadBytes(len);
                    _exeSlots.Add(new SlotOverride { SlotRva = sRva, ExpectedTargetRva = tRva, IsWide = wide, RuBytes = b });
                }

                _exeTargets = ReadStrTargets(br);
                _oxrTargets = ReadStrTargets(br);

                IntPtr dynPoolMem = Marshal.AllocHGlobal(196608);
                _pinnedPools.Add(dynPoolMem);
                PoolCursor dynPool = new PoolCursor { BasePtr = dynPoolMem, Capacity = 196608, Offset = 0 };

                int vrCount = br.ReadInt32();
                _vrFallbackMap = new Dictionary<string, IntPtr>(vrCount, StringComparer.Ordinal);
                for (int i = 0; i < vrCount; i++)
                {
                    string k = Encoding.UTF8.GetString(br.ReadBytes(br.ReadUInt16()));
                    byte[] v = br.ReadBytes(br.ReadUInt16());
                    IntPtr ptr = dynPool.Write(v, false);
                    if (ptr != IntPtr.Zero) _vrFallbackMap[k] = ptr;
                }

                int trCount = br.ReadInt32();
                _trainerMap = new Dictionary<string, IntPtr>(trCount, StringComparer.Ordinal);
                for (int i = 0; i < trCount; i++)
                {
                    string k = Encoding.UTF8.GetString(br.ReadBytes(br.ReadUInt16()));
                    byte[] v = br.ReadBytes(br.ReadUInt16());
                    IntPtr ptr = dynPool.Write(v, false);
                    if (ptr != IntPtr.Zero) _trainerMap[k] = ptr;
                }
            }
        }

        private static List<StrTarget> ReadStrTargets(BinaryReader br)
        {
            int count = br.ReadInt32();
            List<StrTarget> list = new List<StrTarget>(count);
            for (int i = 0; i < count; i++)
            {
                uint tRva = br.ReadUInt32();
                byte[] orig = br.ReadBytes(br.ReadUInt16());
                byte[] ru = br.ReadBytes(br.ReadUInt16());
                int pCount = br.ReadUInt16();
                uint[] ptrs = new uint[pCount];
                for (int p = 0; p < pCount; p++) ptrs[p] = br.ReadUInt32();
                int lCount = br.ReadUInt16();
                uint[] leas = new uint[lCount];
                for (int l = 0; l < lCount; l++) leas[l] = br.ReadUInt32();
                list.Add(new StrTarget { TargetRva = tRva, OrigBytes = orig, RuBytes = ru, PtrSlots = ptrs, LeaInstrs = leas });
            }
            return list;
        }

        public static void CheckDynamicModules()
        {
            try
            {
                if (!_exePatched)
                {
                    IntPtr exeBase = GetModuleHandleW(null);
                    if (exeBase != IntPtr.Zero)
                    {
                        int s1, p1, l1;
                        bool g1;
                        PatchExeModule(exeBase, out s1, out p1, out l1, out g1);
                        _exePatched = true;
                    }
                }

                if (!_oxrPatched && _oxrTargets != null)
                {
                    IntPtr oxrBase = GetModuleHandleW("gtavxr_native_openxr.dll");
                    if (oxrBase != IntPtr.Zero)
                    {
                        int p2, l2;
                        PatchOpenXrModule(oxrBase, out p2, out l2);
                        _oxrPatched = true;
                    }
                }

                if (_trainerMap != null)
                {
                    IntPtr trBase = GetModuleHandleW("gtavxr_trainer.dll");
                    if (trBase != IntPtr.Zero)
                    {
                        bool needsPatch = (trBase != _lastTrainerBase);
                        if (!needsPatch && _trainerTestSlot != IntPtr.Zero)
                        {
                            if (Marshal.ReadIntPtr(_trainerTestSlot) != _trainerTestExpected)
                                needsPatch = true;
                        }
                        if (needsPatch)
                        {
                            IntPtr firstSlot, firstVal;
                            int patched = PatchDynamicTable(trBase, 2, 0, 1, "Previous Trainer Options", _trainerMap, out firstSlot, out firstVal);
                            bool globeOk = PatchTrainerGlobeIndicator(trBase);
                            int weapNamesPatched = PatchTrainerWeaponNames(trBase);
                            bool saveBtnOk = InstallTrainerSaveGameButton(trBase);
                            bool tracerBtnOk = InstallTrainerWeaponTracerColorHook(trBase);
                            if (patched > 0 || globeOk || weapNamesPatched > 0 || saveBtnOk || tracerBtnOk)
                            {
                                _lastTrainerBase = trBase;
                                _trainerTestSlot = firstSlot;
                                _trainerTestExpected = firstVal;
                            }
                        }
                    }
                    else
                    {
                        _lastTrainerBase = IntPtr.Zero;
                        _trainerTestSlot = IntPtr.Zero;
                        _trainerSaveFlagAddr = IntPtr.Zero;
                        _trainerTracerStateAddr = IntPtr.Zero;
                    }
                }
            }
            catch { }
        }

        public static int ConsumeTracerAction()
        {
            IntPtr statePtr = _trainerTracerStateAddr;
            if (statePtr == IntPtr.Zero) return 0;
            try
            {
                int act = Marshal.ReadInt32(statePtr, 0);
                if (act != 0)
                {
                    Marshal.WriteInt32(statePtr, 0, 0);
                    return act;
                }
            }
            catch { }
            return 0;
        }

        public static void SetTracerColorIndex(int idx)
        {
            _pendingTracerColorIdx = idx;
            IntPtr statePtr = _trainerTracerStateAddr;
            IntPtr[] modes = _trainerTracerColorStrPtrs;
            if (statePtr == IntPtr.Zero || modes == null || idx < 0 || idx >= modes.Length) return;
            try
            {
                Marshal.WriteIntPtr(statePtr, 8, modes[idx]);
            }
            catch { }
        }

        public static bool InstallTrainerWeaponTracerColorHook(IntPtr trBase)
        {
            if (trBase == IntPtr.Zero) return false;
            long baseAddr = trBase.ToInt64();
            long origDtorAddr = baseAddr + TR_STR_DTOR_RVA;

            // Verify Hook 1 prologue at 0x062637: 48 8D 8C 24 B0 00 00 00 E8 (lea rcx, [rsp+0xB0]; call ~string)
            IntPtr pre1 = new IntPtr(baseAddr + TR_ATTACH_ITEM_PRE_RVA);
            byte[] exp1 = new byte[] { 0x48, 0x8D, 0x8C, 0x24, 0xB0, 0x00, 0x00, 0x00, 0xE8 };
            for (int i = 0; i < exp1.Length; i++)
            {
                if (Marshal.ReadByte(pre1, i) != exp1[i]) return false;
            }

            // Verify Hook 2 prologue at 0x0626DC: 48 8D 8C 24 50 01 00 00 E8 (lea rcx, [rsp+0x150]; call ~string)
            IntPtr pre2 = new IntPtr(baseAddr + TR_ATTACH_END_PRE_RVA);
            byte[] exp2 = new byte[] { 0x48, 0x8D, 0x8C, 0x24, 0x50, 0x01, 0x00, 0x00, 0xE8 };
            for (int i = 0; i < exp2.Length; i++)
            {
                if (Marshal.ReadByte(pre2, i) != exp2[i]) return false;
            }

            IntPtr call1Addr = new IntPtr(baseAddr + TR_ATTACH_ITEM_CALL_RVA);
            IntPtr call2Addr = new IntPtr(baseAddr + TR_ATTACH_END_CALL_RVA);
            int curDisp1 = Marshal.ReadInt32(call1Addr, 1);
            int curDisp2 = Marshal.ReadInt32(call2Addr, 1);
            if (call1Addr.ToInt64() + 5L + curDisp1 != origDtorAddr ||
                call2Addr.ToInt64() + 5L + curDisp2 != origDtorAddr)
            {
                return (_trainerTracerStateAddr != IntPtr.Zero);
            }

            IntPtr block = AllocNearModule(trBase, 8192);
            if (block == IntPtr.Zero) return false;

            // Layout at dataBase:
            //   +0  : int32 pendingAction (1=A, 2=Left, 3=Right)
            //   +8  : char* currentColorStr
            //   +16 : int32 drewUnderTracerThisFrame (0 or 1)
            //   +32 : uint32[10] CLIP_TRACER component hashes ("Tracer Rounds" / "Магазин с трассерами")
            long dataBase = block.ToInt64();
            IntPtr stateAddr = new IntPtr(dataBase);
            Marshal.WriteInt32(stateAddr, 0, 0);
            Marshal.WriteInt32(stateAddr, 16, 0);

            uint[] tracerRoundHashes = new uint[]
            {
                0x25CAAEAFu, 0x902DA26Eu, 0xC6D8E476u, 0x7FEA36ECu, 0xF6649745u,
                0xEF2C78C1u, 0x1757F566u, 0x8765C68Au, 0x822060A9u, 0xD77A22D2u
            };
            for (int i = 0; i < tracerRoundHashes.Length; i++)
            {
                Marshal.WriteInt32(stateAddr, 32 + i * 4, unchecked((int)tracerRoundHashes[i]));
            }

            PoolCursor dataPool = new PoolCursor { BasePtr = block, Capacity = 4096, Offset = 96 };
            string[] colorLabels = VrTracerAndAmmoManager.ColorNames;
            IntPtr[] modePtrs = new IntPtr[colorLabels.Length];
            for (int i = 0; i < colorLabels.Length; i++)
            {
                modePtrs[i] = dataPool.Write(Encoding.UTF8.GetBytes(colorLabels[i]), false);
                if (modePtrs[i] == IntPtr.Zero) return false;
            }

            IntPtr labelPtr = dataPool.Write(Encoding.UTF8.GetBytes("Цвет трассеров"), false);
            IntPtr tipPtr = dataPool.Write(Encoding.UTF8.GetBytes("Влево / Вправо / A: выбрать цвет трассеров пуль в VR (работает на любом оружии)."), false);
            if (labelPtr == IntPtr.Zero || tipPtr == IntPtr.Zero)
                return false;

            _trainerTracerColorStrPtrs = modePtrs;
            int initIdx = (_pendingTracerColorIdx >= 0 && _pendingTracerColorIdx < modePtrs.Length) ? _pendingTracerColorIdx : 0;
            Marshal.WriteIntPtr(stateAddr, 8, modePtrs[initIdx]);

            // Code layout in stub page (dataBase + 4096):
            //   +0   : DrawTracerSpinnerHelper(rcx = Menu* thisMenu)
            //   +512 : Hook1_AfterComponentItem (places spinner directly below "Магазин с трассерами")
            //   +768 : Hook2_BeforeTintsHeader  (fallback if current weapon has no Mk2 Tracer Rounds item)
            long codePage = dataBase + 4096L;
            long helperAddr = codePage;
            long stub1Addr  = codePage + 512L;
            long stub2Addr  = codePage + 768L;

            long rel1 = stub1Addr - (call1Addr.ToInt64() + 5L);
            long rel2 = stub2Addr - (call2Addr.ToInt64() + 5L);
            if (rel1 < int.MinValue || rel1 > int.MaxValue || rel2 < int.MinValue || rel2 > int.MaxValue)
                return false;

            byte[] helperBytes = BuildDrawTracerSpinnerHelper(helperAddr, baseAddr, stateAddr.ToInt64(), labelPtr.ToInt64(), tipPtr.ToInt64());
            byte[] stub1Bytes  = BuildAttachItemTracerStub(stub1Addr, origDtorAddr, helperAddr, stateAddr.ToInt64());
            byte[] stub2Bytes  = BuildAttachEndTracerStub(stub2Addr, origDtorAddr, helperAddr, stateAddr.ToInt64());

            Marshal.Copy(helperBytes, 0, new IntPtr(helperAddr), helperBytes.Length);
            Marshal.Copy(stub1Bytes,  0, new IntPtr(stub1Addr),  stub1Bytes.Length);
            Marshal.Copy(stub2Bytes,  0, new IntPtr(stub2Addr),  stub2Bytes.Length);

            uint oldCodeProt;
            if (!VirtualProtect(new IntPtr(codePage), new UIntPtr(4096), PAGE_EXECUTE_READ, out oldCodeProt))
                return false;
            FlushInstructionCache(GetCurrentProcess(), new IntPtr(codePage), new UIntPtr(1024));

            _trainerTracerStateAddr = stateAddr;
            bool ok1 = WriteInt32ExecProtected(new IntPtr(call1Addr.ToInt64() + 1L), (int)rel1);
            bool ok2 = WriteInt32ExecProtected(new IntPtr(call2Addr.ToInt64() + 1L), (int)rel2);
            if (ok1) FlushInstructionCache(GetCurrentProcess(), call1Addr, new UIntPtr(5));
            if (ok2) FlushInstructionCache(GetCurrentProcess(), call2Addr, new UIntPtr(5));
            return (ok1 && ok2);
        }

        // Helper(rcx = Menu* thisMenu): renders "Цвет трассеров < ... >" spinner
        private static byte[] BuildDrawTracerSpinnerHelper(long stubAddr, long trBase, long stateAddr, long labelAddr, long tipAddr)
        {
            long fnCtor = trBase + TR_STR_CTOR_RVA;
            long fnDtor = trBase + TR_STR_DTOR_RVA;
            long fnOption = trBase + TR_MENU_OPTION_RVA;
            long fnShowTip = trBase + TR_MENU_SHOWTIP_RVA;
            long fnIsPressed = trBase + TR_MENU_ISPRESSED_RVA;

            List<byte> c = new List<byte>(256);

            // push rbx; sub rsp, 0x90; mov rbx, rcx
            c.Add(0x53);
            c.AddRange(new byte[] { 0x48, 0x81, 0xEC, 0x90, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0x48, 0x8B, 0xD9 });
            c.AddRange(new byte[] { 0x48, 0x85, 0xDB });
            c.AddRange(new byte[] { 0x0F, 0x84 }); int jeNullDispPos = c.Count; c.AddRange(new byte[4]);

            // std::string(&[rsp+0x60], *(char**)(stateAddr + 8))
            c.AddRange(new byte[] { 0x48, 0x8B, 0x15 }); EmitRel32(c, stubAddr, stateAddr + 8L);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x60 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnCtor);

            // std::string(&[rsp+0x40], "Цвет трассеров")
            c.AddRange(new byte[] { 0x48, 0x8D, 0x15 }); EmitRel32(c, stubAddr, labelAddr);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnCtor);

            // Menu::Option(rbx, &[rsp+0x40], 2 /*spinner*/, &[rsp+0x60], -1, 0, 0)
            c.AddRange(new byte[] { 0xC7, 0x44, 0x24, 0x30, 0x00, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0xC7, 0x44, 0x24, 0x28, 0x00, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0xC7, 0x44, 0x24, 0x20, 0xFF, 0xFF, 0xFF, 0xFF });
            c.AddRange(new byte[] { 0x4C, 0x8D, 0x4C, 0x24, 0x60 });
            c.AddRange(new byte[] { 0x41, 0xB8, 0x02, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0x48, 0x8D, 0x54, 0x24, 0x40 });
            c.AddRange(new byte[] { 0x48, 0x8B, 0xCB });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnOption);
            c.AddRange(new byte[] { 0x88, 0x84, 0x24, 0x80, 0x00, 0x00, 0x00 });

            // ~std::string(&[rsp+0x40]); ~std::string(&[rsp+0x60])
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x60 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);

            // if (hovered == 0) goto done
            c.AddRange(new byte[] { 0x80, 0xBC, 0x24, 0x80, 0x00, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0x0F, 0x84 }); int jeNotHovDispPos = c.Count; c.AddRange(new byte[4]);

            // Show tooltip
            c.AddRange(new byte[] { 0x48, 0x8D, 0x15 }); EmitRel32(c, stubAddr, tipAddr);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnCtor);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x54, 0x24, 0x40 });
            c.AddRange(new byte[] { 0x48, 0x8B, 0xCB });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnShowTip);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);

            // Check Menu::IsPressed(rbx) (1=Select/A, 2=Left, 3=Right)
            c.AddRange(new byte[] { 0x48, 0x8B, 0xCB });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnIsPressed);
            c.AddRange(new byte[] { 0x83, 0xF8, 0x01 });
            c.AddRange(new byte[] { 0x0F, 0x8C }); int jlSkipDispPos = c.Count; c.AddRange(new byte[4]);
            c.AddRange(new byte[] { 0x83, 0xF8, 0x03 });
            c.AddRange(new byte[] { 0x0F, 0x8F }); int jgSkipDispPos = c.Count; c.AddRange(new byte[4]);
            c.AddRange(new byte[] { 0x89, 0x05 }); EmitRel32(c, stubAddr, stateAddr);

            int doneOff = c.Count;
            c.AddRange(new byte[] { 0x48, 0x81, 0xC4, 0x90, 0x00, 0x00, 0x00 });
            c.Add(0x5B);
            c.Add(0xC3);

            byte[] arr = c.ToArray();
            Buffer.BlockCopy(BitConverter.GetBytes(doneOff - (jeNullDispPos + 4)), 0, arr, jeNullDispPos, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(doneOff - (jeNotHovDispPos + 4)), 0, arr, jeNotHovDispPos, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(doneOff - (jlSkipDispPos + 4)), 0, arr, jlSkipDispPos, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(doneOff - (jgSkipDispPos + 4)), 0, arr, jgSkipDispPos, 4);
            return arr;
        }

        // Hook 1 at 0x06263F: after drawing each component row, if compHash ([rsp+0x50] before call) is any of the 10 Tracer Rounds hashes,
        // immediately render "Цвет трассеров" right underneath "Магазин с трассерами"!
        private static byte[] BuildAttachItemTracerStub(long stubAddr, long fnDtor, long fnHelper, long stateAddr)
        {
            List<byte> c = new List<byte>(96);
            // sub rsp, 0x28 (caller pushed 8-byte retaddr -> rsp is 16-byte aligned! Original [rsp+0x50] is now [rsp+0x80], [rsp+0x1F8] is [rsp+0x228])
            c.AddRange(new byte[] { 0x48, 0x83, 0xEC, 0x28 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);

            // eax = compHash at [rsp + 0x80]
            c.AddRange(new byte[] { 0x8B, 0x84, 0x24, 0x80, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0x48, 0x8D, 0x15 }); EmitRel32(c, stubAddr, stateAddr + 32L);
            c.AddRange(new byte[] { 0x33, 0xC9 }); // xor ecx, ecx
            int loopOff = c.Count;
            c.AddRange(new byte[] { 0x3B, 0x04, 0x8A }); // cmp eax, [rdx + rcx*4]
            c.Add(0x74); int jeMatchPos = c.Count; c.Add(0);
            c.AddRange(new byte[] { 0xFF, 0xC1 }); // inc ecx
            c.AddRange(new byte[] { 0x83, 0xF9, 0x0A }); // cmp ecx, 10
            c.Add(0x7C); c.Add(unchecked((byte)checked((sbyte)(loopOff - (c.Count + 1)))));
            c.Add(0xEB); int jmpDonePos = c.Count; c.Add(0);

            int matchOff = c.Count;
            // *(int32*)(stateAddr + 16) = 1; rcx = [rsp + 0x228] (thisMenu); call fnHelper
            c.AddRange(new byte[] { 0xC7, 0x05 }); EmitRel32(c, stubAddr, stateAddr + 16L); c.AddRange(new byte[] { 0x01, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0x48, 0x8B, 0x8C, 0x24, 0x28, 0x02, 0x00, 0x00 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnHelper);

            int doneOff = c.Count;
            c.AddRange(new byte[] { 0x48, 0x83, 0xC4, 0x28 });
            c.Add(0xC3);

            byte[] arr = c.ToArray();
            arr[jeMatchPos] = unchecked((byte)checked((sbyte)(matchOff - (jeMatchPos + 1))));
            arr[jmpDonePos] = unchecked((byte)checked((sbyte)(doneOff - (jmpDonePos + 1))));
            return arr;
        }

        // Hook 2 at 0x0626E4: if the weapon didn't have a Mk2 Tracer Rounds item, draw "Цвет трассеров" at the bottom of Attachments, and reset flag!
        private static byte[] BuildAttachEndTracerStub(long stubAddr, long fnDtor, long fnHelper, long stateAddr)
        {
            List<byte> c = new List<byte>(64);
            c.AddRange(new byte[] { 0x48, 0x83, 0xEC, 0x28 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);

            // cmp dword ptr [rip + stateAddr + 16], 0
            c.AddRange(new byte[] { 0x83, 0x3D }); EmitRel32(c, stubAddr, stateAddr + 16L); c.Add(0x00);
            c.Add(0x75); int jnzResetPos = c.Count; c.Add(0);

            // rcx = [rsp + 0x228] (thisMenu); call fnHelper
            c.AddRange(new byte[] { 0x48, 0x8B, 0x8C, 0x24, 0x28, 0x02, 0x00, 0x00 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnHelper);

            int resetOff = c.Count;
            c.AddRange(new byte[] { 0xC7, 0x05 }); EmitRel32(c, stubAddr, stateAddr + 16L); c.AddRange(new byte[] { 0x00, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0x48, 0x83, 0xC4, 0x28 });
            c.Add(0xC3);

            byte[] arr = c.ToArray();
            arr[jnzResetPos] = unchecked((byte)checked((sbyte)(resetOff - (jnzResetPos + 1))));
            return arr;
        }

        public static bool ConsumeSaveRequest()
        {
            IntPtr flagPtr = _trainerSaveFlagAddr;
            if (flagPtr == IntPtr.Zero) return false;
            try
            {
                if (Marshal.ReadInt32(flagPtr) != 0)
                {
                    Marshal.WriteInt32(flagPtr, 0);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static bool InstallTrainerSaveGameButton(IntPtr trBase)
        {
            if (trBase == IntPtr.Zero) return false;
            long baseAddr = trBase.ToInt64();

            IntPtr preAddr = new IntPtr(baseAddr + TR_MAIN_PRE_RVA);
            if (Marshal.ReadByte(preAddr, 0) != 0x48 ||
                Marshal.ReadByte(preAddr, 1) != 0x8D ||
                Marshal.ReadByte(preAddr, 2) != 0x8C ||
                Marshal.ReadByte(preAddr, 3) != 0x24 ||
                Marshal.ReadByte(preAddr, 4) != 0x00 ||
                Marshal.ReadByte(preAddr, 5) != 0x02 ||
                Marshal.ReadByte(preAddr, 6) != 0x00 ||
                Marshal.ReadByte(preAddr, 7) != 0x00 ||
                Marshal.ReadByte(preAddr, 8) != 0xE8)
            {
                return false;
            }

            IntPtr callAddr = new IntPtr(baseAddr + TR_MAIN_CALL_RVA);
            int curDisp = Marshal.ReadInt32(callAddr, 1);
            long origDtorAddr = baseAddr + TR_STR_DTOR_RVA;
            if (callAddr.ToInt64() + 5L + curDisp != origDtorAddr)
            {
                return (_trainerSaveFlagAddr != IntPtr.Zero);
            }

            IntPtr block = AllocNearModule(trBase, 8192);
            if (block == IntPtr.Zero) return false;

            long dataBase = block.ToInt64();
            IntPtr flagAddr = new IntPtr(dataBase);
            Marshal.WriteInt32(flagAddr, 0, 0);
            Marshal.WriteIntPtr(flagAddr, 8, IntPtr.Zero);

            PoolCursor dataPool = new PoolCursor { BasePtr = block, Capacity = 4096, Offset = 16 };
            IntPtr emptyPtr = dataPool.Write(new byte[0], false);
            IntPtr labelPtr = dataPool.Write(Encoding.UTF8.GetBytes("Сохранить игру"), false);
            IntPtr tipPtr = dataPool.Write(Encoding.UTF8.GetBytes("Открывает меню сохранения сюжетного режима GTA V (сохраняется в профиль GTAVXR)."), false);
            if (emptyPtr == IntPtr.Zero || labelPtr == IntPtr.Zero || tipPtr == IntPtr.Zero)
                return false;

            IntPtr stubPtr = new IntPtr(dataBase + 4096L);
            long newCallRel = stubPtr.ToInt64() - (callAddr.ToInt64() + 5L);
            if (newCallRel < int.MinValue || newCallRel > int.MaxValue)
                return false;

            byte[] stubBytes = BuildTrainerSaveStub(
                stubPtr.ToInt64(),
                baseAddr,
                flagAddr.ToInt64(),
                emptyPtr.ToInt64(),
                labelPtr.ToInt64(),
                tipPtr.ToInt64());

            Marshal.Copy(stubBytes, 0, stubPtr, stubBytes.Length);

            uint oldCodeProt;
            if (!VirtualProtect(stubPtr, new UIntPtr(4096), PAGE_EXECUTE_READ, out oldCodeProt))
                return false;
            FlushInstructionCache(GetCurrentProcess(), stubPtr, new UIntPtr((uint)stubBytes.Length));

            _trainerSaveFlagAddr = flagAddr;
            bool patched = WriteInt32ExecProtected(new IntPtr(callAddr.ToInt64() + 1L), (int)newCallRel);
            if (patched)
                FlushInstructionCache(GetCurrentProcess(), callAddr, new UIntPtr(5));
            return patched;
        }

        private static void EmitRel32(List<byte> c, long stubAddr, long targetAddr)
        {
            int dispPos = c.Count;
            c.AddRange(new byte[4]);
            int rel = checked((int)(targetAddr - (stubAddr + dispPos + 4L)));
            byte[] b = BitConverter.GetBytes(rel);
            c[dispPos] = b[0];
            c[dispPos + 1] = b[1];
            c[dispPos + 2] = b[2];
            c[dispPos + 3] = b[3];
        }

        private static byte[] BuildTrainerSaveStub(long stubAddr, long trBase, long flagAddr, long emptyAddr, long labelAddr, long tipAddr)
        {
            long fnCtor = trBase + TR_STR_CTOR_RVA;
            long fnDtor = trBase + TR_STR_DTOR_RVA;
            long fnOption = trBase + TR_MENU_OPTION_RVA;
            long fnShowTip = trBase + TR_MENU_SHOWTIP_RVA;
            long fnIsPressed = trBase + TR_MENU_ISPRESSED_RVA;

            List<byte> c = new List<byte>(256);

            c.Add(0x53);
            c.AddRange(new byte[] { 0x48, 0x81, 0xEC, 0x90, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0x48, 0x8B, 0x9C, 0x24, 0xE8, 0x02, 0x00, 0x00 });
            // Cache Menu* thisMenu at [flagAddr + 8] so C# can query IsTrainerMenuOpen()!
            c.AddRange(new byte[] { 0x48, 0x89, 0x1D }); EmitRel32(c, stubAddr, flagAddr + 8L);

            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);

            c.AddRange(new byte[] { 0x48, 0x8D, 0x15 }); EmitRel32(c, stubAddr, emptyAddr);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x60 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnCtor);

            c.AddRange(new byte[] { 0x48, 0x8D, 0x15 }); EmitRel32(c, stubAddr, labelAddr);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnCtor);

            c.AddRange(new byte[] { 0xC7, 0x44, 0x24, 0x30, 0x00, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0xC7, 0x44, 0x24, 0x28, 0x00, 0x00, 0x00, 0x00 });
            c.AddRange(new byte[] { 0xC7, 0x44, 0x24, 0x20, 0xFF, 0xFF, 0xFF, 0xFF });
            c.AddRange(new byte[] { 0x4C, 0x8D, 0x4C, 0x24, 0x60 });
            c.AddRange(new byte[] { 0x45, 0x33, 0xC0 });
            c.AddRange(new byte[] { 0x48, 0x8D, 0x54, 0x24, 0x40 });
            c.AddRange(new byte[] { 0x48, 0x8B, 0xCB });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnOption);
            c.AddRange(new byte[] { 0x88, 0x84, 0x24, 0x80, 0x00, 0x00, 0x00 });

            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x60 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);

            c.AddRange(new byte[] { 0x80, 0xBC, 0x24, 0x80, 0x00, 0x00, 0x00, 0x00 });
            c.Add(0x74); int jeDonePos = c.Count; c.Add(0);

            c.AddRange(new byte[] { 0x48, 0x8D, 0x15 }); EmitRel32(c, stubAddr, tipAddr);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnCtor);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x54, 0x24, 0x40 });
            c.AddRange(new byte[] { 0x48, 0x8B, 0xCB });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnShowTip);
            c.AddRange(new byte[] { 0x48, 0x8D, 0x4C, 0x24, 0x40 });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnDtor);

            c.AddRange(new byte[] { 0x48, 0x8B, 0xCB });
            c.Add(0xE8); EmitRel32(c, stubAddr, fnIsPressed);
            c.AddRange(new byte[] { 0x83, 0xF8, 0x01 });
            c.Add(0x75); int jneDonePos = c.Count; c.Add(0);

            c.AddRange(new byte[] { 0xC6, 0x43, 0x18, 0x00 });
            c.AddRange(new byte[] { 0xC6, 0x43, 0x19, 0x00 });
            c.AddRange(new byte[] { 0x48, 0x8D, 0x05 }); EmitRel32(c, stubAddr, flagAddr);
            c.AddRange(new byte[] { 0xC7, 0x00, 0x01, 0x00, 0x00, 0x00 });

            int doneOff = c.Count;
            c.AddRange(new byte[] { 0x48, 0x81, 0xC4, 0x90, 0x00, 0x00, 0x00 });
            c.Add(0x5B);
            c.Add(0xC3);

            byte[] arr = c.ToArray();
            arr[jeDonePos] = checked((byte)(doneOff - (jeDonePos + 1)));
            arr[jneDonePos] = checked((byte)(doneOff - (jneDonePos + 1)));
            return arr;
        }

        public static int PatchTrainerWeaponNames(IntPtr trBase)
        {
            if (trBase == IntPtr.Zero || _ruWeaponHashNames == null) return 0;
            long baseAddr = trBase.ToInt64();
            int count = 0;

            if (_ruCategoryPtrs != null)
            {
                for (int i = 0; i < _ruCategoryPtrs.Length; i++)
                {
                    IntPtr catSlot = new IntPtr(baseAddr + TR_WEAP_CATS_RVA + i * 8);
                    if (_ruCategoryPtrs[i] != IntPtr.Zero && WritePointerProtected(catSlot, _ruCategoryPtrs[i]))
                        count++;
                }
            }

            for (int i = 0; i < TR_WEAP_NAMES_COUNT; i++)
            {
                long entryAddr = baseAddr + TR_WEAP_NAMES_RVA + i * 16;
                uint hash = unchecked((uint)Marshal.ReadInt32(new IntPtr(entryAddr)));
                uint pad = unchecked((uint)Marshal.ReadInt32(new IntPtr(entryAddr + 4)));
                if (pad != 0) continue;

                IntPtr ruPtr;
                if (_ruWeaponHashNames.TryGetValue(hash, out ruPtr) && ruPtr != IntPtr.Zero)
                {
                    if (WritePointerProtected(new IntPtr(entryAddr + 8), ruPtr))
                        count++;
                }
            }
            return count;
        }

        public static bool PatchTrainerGlobeIndicator(IntPtr trBase)
        {
            if (trBase == IntPtr.Zero || _trainerMap == null)
                return false;

            IntPtr ptrOn, ptrEnabled;
            if (!_trainerMap.TryGetValue("ON", out ptrOn) || !_trainerMap.TryGetValue("Enabled", out ptrEnabled))
                return false;

            string ruOn = ReadUtf8String(ptrOn, 64);
            string ruEnabled = ReadUtf8String(ptrEnabled, 64);
            if (string.IsNullOrEmpty(ruOn) || string.IsNullOrEmpty(ruEnabled))
                return false;

            IntPtr nearMem = AllocNearModule(trBase, 4096);
            if (nearMem == IntPtr.Zero)
                return false;

            PoolCursor pool = new PoolCursor { BasePtr = nearMem, Capacity = 4096, Offset = 0 };
            IntPtr nearOn = pool.Write(Encoding.UTF8.GetBytes(ruOn), false);
            IntPtr nearEnabled = pool.Write(Encoding.UTF8.GetBytes(ruEnabled), false);

            uint oldP;
            VirtualProtect(nearMem, new UIntPtr(4096), PAGE_READONLY, out oldP);

            long baseAddr = trBase.ToInt64();
            bool ok1 = RedirectLeaRdx(new IntPtr(baseAddr + TR_LEA_ENABLED_RVA), nearOn);
            bool ok2 = RedirectLeaRdx(new IntPtr(baseAddr + TR_LEA_ACTIVADO_RVA), nearEnabled);

            IntPtr colBase = new IntPtr(baseAddr + TR_GLOBE_COLORS_RVA);
            bool ok3 = false;
            if (Marshal.ReadByte(colBase, 0) == 0xC7 && Marshal.ReadByte(colBase, 1) == 0x84 && Marshal.ReadByte(colBase, 2) == 0x24 &&
                Marshal.ReadByte(colBase, 11) == 0xC7 && Marshal.ReadByte(colBase, 22) == 0xC7 && Marshal.ReadByte(colBase, 33) == 0xC7 &&
                Marshal.ReadByte(colBase, 44) == 0xC7 && Marshal.ReadByte(colBase, 55) == 0xC7 && Marshal.ReadByte(colBase, 66) == 0xC7 &&
                Marshal.ReadByte(colBase, 77) == 0xC7)
            {
                uint oldExec;
                if (VirtualProtect(colBase, new UIntPtr(88), PAGE_EXECUTE_READWRITE, out oldExec))
                {
                    Marshal.WriteInt32(colBase, 7, 20);
                    Marshal.WriteInt32(colBase, 18, 255);
                    Marshal.WriteInt32(colBase, 29, 60);
                    Marshal.WriteInt32(colBase, 40, 255);

                    Marshal.WriteInt32(colBase, 51, 135);
                    Marshal.WriteInt32(colBase, 62, 135);
                    Marshal.WriteInt32(colBase, 73, 135);
                    Marshal.WriteInt32(colBase, 84, 185);

                    uint dummy;
                    VirtualProtect(colBase, new UIntPtr(88), oldExec, out dummy);
                    ok3 = true;
                }
            }

            if (ok1 || ok2 || ok3)
                FlushInstructionCache(GetCurrentProcess(), trBase, UIntPtr.Zero);

            return (ok1 && ok2);
        }

        private static bool RedirectLeaRdx(IntPtr instrAddr, IntPtr targetStr)
        {
            if (targetStr == IntPtr.Zero) return false;
            if (Marshal.ReadByte(instrAddr, 0) != 0x48 ||
                Marshal.ReadByte(instrAddr, 1) != 0x8D ||
                Marshal.ReadByte(instrAddr, 2) != 0x15)
            {
                return false;
            }
            long rel = targetStr.ToInt64() - (instrAddr.ToInt64() + 7L);
            if (rel < int.MinValue || rel > int.MaxValue)
                return false;
            return WriteInt32ExecProtected(new IntPtr(instrAddr.ToInt64() + 3L), (int)rel);
        }

        private static uint GetModuleSizeOfImage(IntPtr modBase)
        {
            if (modBase == IntPtr.Zero) return 0u;
            if (Marshal.ReadInt16(modBase, 0) != 0x5A4D) return 0u;
            int e_lfanew = Marshal.ReadInt32(modBase, 0x3C);
            if (e_lfanew < 0x40 || e_lfanew > 0x1000) return 0u;
            if (Marshal.ReadInt32(modBase, e_lfanew) != 0x00004550) return 0u;
            return unchecked((uint)Marshal.ReadInt32(modBase, e_lfanew + 0x50));
        }

        public static void PatchExeModule(IntPtr exeBase, out int slotsPatched, out int ptrsPatched, out int leasPatched, out bool pauseGripHooked)
        {
            slotsPatched = 0;
            ptrsPatched = 0;
            leasPatched = 0;
            pauseGripHooked = false;

            if (GetModuleSizeOfImage(exeBase) < 0x1800000u) return;

            _exeBaseCached = exeBase;
            ResolveGPadAddress(exeBase);
            pauseGripHooked = InstallPauseGripFilter(exeBase);

            if (_exeSlots == null) return;

            uint poolSize = 131072;
            IntPtr nearMem = AllocNearModule(exeBase, poolSize);
            bool isNear = (nearMem != IntPtr.Zero);
            if (!isNear)
            {
                nearMem = Marshal.AllocHGlobal((int)poolSize);
                _pinnedPools.Add(nearMem);
            }
            PoolCursor pool = new PoolCursor { BasePtr = nearMem, Capacity = (int)poolSize, Offset = 0 };

            long baseAddr = exeBase.ToInt64();
            foreach (SlotOverride so in _exeSlots)
            {
                IntPtr slotAddr = new IntPtr(baseAddr + so.SlotRva);
                IntPtr expectedPtr = new IntPtr(baseAddr + so.ExpectedTargetRva);
                if (Marshal.ReadIntPtr(slotAddr) == expectedPtr)
                {
                    IntPtr ruPtr = pool.Write(so.RuBytes, so.IsWide);
                    if (ruPtr != IntPtr.Zero && WritePointerProtected(slotAddr, ruPtr))
                        slotsPatched++;
                }
            }

            if (slotsPatched == 0 && _vrFallbackMap != null && _vrFallbackMap.Count > 0)
            {
                IntPtr dummy1, dummy2;
                slotsPatched += PatchDynamicTable(exeBase, 3, 0, 2, "SETTINGS / AJUSTES", _vrFallbackMap, out dummy1, out dummy2);
            }

            ApplyStrTargets(exeBase, _exeTargets, pool, isNear, ref ptrsPatched, ref leasPatched);

            if (isNear)
            {
                uint oldP;
                VirtualProtect(nearMem, new UIntPtr(poolSize), PAGE_READONLY, out oldP);
            }
            if (leasPatched > 0 || pauseGripHooked)
                FlushInstructionCache(GetCurrentProcess(), exeBase, UIntPtr.Zero);
        }

        private static void ResolveGPadAddress(IntPtr exeBase)
        {
            long baseAddr = exeBase.ToInt64();
            IntPtr movsdAddr = new IntPtr(baseAddr + GPAD_MOVSD_RVA);
            if (Marshal.ReadByte(movsdAddr, 0) == 0xF2 &&
                Marshal.ReadByte(movsdAddr, 1) == 0x0F &&
                Marshal.ReadByte(movsdAddr, 2) == 0x11 &&
                Marshal.ReadByte(movsdAddr, 3) == 0x05)
            {
                int disp = Marshal.ReadInt32(movsdAddr, 4);
                _gPadAddr = new IntPtr(movsdAddr.ToInt64() + 8L + disp);
            }
        }

        private static bool InstallPauseGripFilter(IntPtr exeBase)
        {
            long baseAddr = exeBase.ToInt64();
            IntPtr preAddr = new IntPtr(baseAddr + MAP_CALL_PRE_RVA);
            if (Marshal.ReadByte(preAddr, 0) != 0x44 ||
                Marshal.ReadByte(preAddr, 1) != 0x88 ||
                Marshal.ReadByte(preAddr, 2) != 0x7C ||
                Marshal.ReadByte(preAddr, 3) != 0x24 ||
                Marshal.ReadByte(preAddr, 4) != 0x20 ||
                Marshal.ReadByte(preAddr, 5) != 0xE8)
            {
                return false;
            }

            IntPtr callAddr = new IntPtr(baseAddr + MAP_CALL_RVA);
            int curDisp = Marshal.ReadInt32(callAddr, 1);
            long origFnAddr = baseAddr + MAP_FN_RVA;
            if (callAddr.ToInt64() + 5L + curDisp != origFnAddr)
                return false;

            IntPtr block = AllocNearModule(exeBase, 8192);
            if (block == IntPtr.Zero)
                return false;

            IntPtr statePtr = block;
            IntPtr stubPtr = new IntPtr(block.ToInt64() + 4096L);
            for (int z = 0; z < 48; z += 4)
                Marshal.WriteInt32(statePtr, z, 0);

            long newCallRel = stubPtr.ToInt64() - (callAddr.ToInt64() + 5L);
            if (newCallRel < int.MinValue || newCallRel > int.MaxValue)
                return false;

            byte[] stubBytes = BuildPauseGripStub(stubPtr.ToInt64(), origFnAddr, statePtr.ToInt64());
            Marshal.Copy(stubBytes, 0, stubPtr, stubBytes.Length);

            uint oldCodeProt;
            if (!VirtualProtect(stubPtr, new UIntPtr(4096), PAGE_EXECUTE_READ, out oldCodeProt))
                return false;
            FlushInstructionCache(GetCurrentProcess(), stubPtr, new UIntPtr((uint)stubBytes.Length));

            _rawPadStateAddr = statePtr;
            return WriteInt32ExecProtected(new IntPtr(callAddr.ToInt64() + 1L), (int)newCallRel);
        }

        private static byte[] BuildPauseGripStub(long stubAddr, long origFnAddr, long stateAddr)
        {
            List<byte> c = new List<byte>();
            c.AddRange(new byte[] { 0x48, 0x83, 0xEC, 0x38 });
            c.AddRange(new byte[] { 0x0F, 0xB6, 0x44, 0x24, 0x60, 0x88, 0x44, 0x24, 0x20 });
            c.AddRange(new byte[] { 0x0F, 0xB6, 0x44, 0x24, 0x68, 0x88, 0x44, 0x24, 0x28 });
            c.Add(0xE8);
            int callDispPos = c.Count;
            c.AddRange(new byte[4]);
            c.AddRange(new byte[] { 0x4C, 0x8D, 0x05 });
            int stateDispPos = c.Count;
            c.AddRange(new byte[4]);

            // Save unfiltered raw Quest 3 controller buttons BEFORE GTAVXR button_map/left_realistic zeroes gPad!
            // [r8+0x10]=A, [r8+0x14]=B, [r8+0x18]=X (Left Bottom!), [r8+0x1C]=Y (Left Top!), [r8+0x20]=RT
            c.AddRange(new byte[] { 0x8B, 0x48, 0x20, 0x41, 0x89, 0x48, 0x10 });
            c.AddRange(new byte[] { 0x8B, 0x48, 0x24, 0x41, 0x89, 0x48, 0x14 });
            c.AddRange(new byte[] { 0x8B, 0x48, 0x28, 0x41, 0x89, 0x48, 0x18 });
            c.AddRange(new byte[] { 0x8B, 0x48, 0x2C, 0x41, 0x89, 0x48, 0x1C });
            c.AddRange(new byte[] { 0x8B, 0x48, 0x14, 0x41, 0x89, 0x48, 0x20 });

            c.AddRange(new byte[] { 0x80, 0x7C, 0x24, 0x60, 0x00, 0x75 });
            int jnzPausedPos = c.Count;
            c.Add(0);

            c.AddRange(new byte[] { 0x31, 0xC9, 0x83, 0x78, 0x18, 0x00, 0x74, 0x02, 0xB1, 0x0A, 0x41, 0x88, 0x08 });
            c.AddRange(new byte[] { 0x31, 0xC9, 0x83, 0x78, 0x1C, 0x00, 0x74, 0x02, 0xB1, 0x0A, 0x41, 0x88, 0x48, 0x01 });
            c.Add(0xEB);
            int jmpEpi1Pos = c.Count;
            c.Add(0);

            int pausedBranchOff = c.Count;
            c.AddRange(new byte[] { 0x83, 0x78, 0x18, 0x00, 0x75, 0x06 });
            c.AddRange(new byte[] { 0x41, 0xC6, 0x00, 0x00, 0xEB });
            int jmpCheckRb1Pos = c.Count;
            c.Add(0);
            c.AddRange(new byte[] { 0x41, 0x0F, 0xB6, 0x08 });
            c.AddRange(new byte[] { 0x80, 0xF9, 0x02, 0x73, 0x07 });
            c.AddRange(new byte[] { 0xFE, 0xC1, 0x41, 0x88, 0x08, 0xEB });
            int jmpCheckRb2Pos = c.Count;
            c.Add(0);
            c.AddRange(new byte[] { 0xC7, 0x40, 0x18, 0x00, 0x00, 0x00, 0x00 });

            int checkRbOff = c.Count;
            c.AddRange(new byte[] { 0x83, 0x78, 0x1C, 0x00, 0x75, 0x07 });
            c.AddRange(new byte[] { 0x41, 0xC6, 0x40, 0x01, 0x00, 0xEB });
            int jmpEpi2Pos = c.Count;
            c.Add(0);
            c.AddRange(new byte[] { 0x41, 0x0F, 0xB6, 0x48, 0x01 });
            c.AddRange(new byte[] { 0x80, 0xF9, 0x02, 0x73, 0x08 });
            c.AddRange(new byte[] { 0xFE, 0xC1, 0x41, 0x88, 0x48, 0x01, 0xEB });
            int jmpEpi3Pos = c.Count;
            c.Add(0);
            c.AddRange(new byte[] { 0xC7, 0x40, 0x1C, 0x00, 0x00, 0x00, 0x00 });

            int epilogueOff = c.Count;
            c.AddRange(new byte[] { 0x48, 0x83, 0xC4, 0x38, 0xC3 });

            byte[] arr = c.ToArray();
            int callRel = checked((int)(origFnAddr - (stubAddr + callDispPos + 4)));
            Buffer.BlockCopy(BitConverter.GetBytes(callRel), 0, arr, callDispPos, 4);
            int stateRel = checked((int)(stateAddr - (stubAddr + stateDispPos + 4)));
            Buffer.BlockCopy(BitConverter.GetBytes(stateRel), 0, arr, stateDispPos, 4);

            arr[jnzPausedPos] = checked((byte)(pausedBranchOff - (jnzPausedPos + 1)));
            arr[jmpEpi1Pos] = checked((byte)(epilogueOff - (jmpEpi1Pos + 1)));
            arr[jmpCheckRb1Pos] = checked((byte)(checkRbOff - (jmpCheckRb1Pos + 1)));
            arr[jmpCheckRb2Pos] = checked((byte)(checkRbOff - (jmpCheckRb2Pos + 1)));
            arr[jmpEpi2Pos] = checked((byte)(epilogueOff - (jmpEpi2Pos + 1)));
            arr[jmpEpi3Pos] = checked((byte)(epilogueOff - (jmpEpi3Pos + 1)));
            return arr;
        }

        public static void PatchOpenXrModule(IntPtr oxrBase, out int ptrsPatched, out int leasPatched)
        {
            ptrsPatched = 0;
            leasPatched = 0;
            uint poolSize = 4096;
            IntPtr nearMem = AllocNearModule(oxrBase, poolSize);
            if (nearMem == IntPtr.Zero) return;
            PoolCursor pool = new PoolCursor { BasePtr = nearMem, Capacity = (int)poolSize, Offset = 0 };

            ApplyStrTargets(oxrBase, _oxrTargets, pool, true, ref ptrsPatched, ref leasPatched);

            uint oldP;
            VirtualProtect(nearMem, new UIntPtr(poolSize), PAGE_READONLY, out oldP);
            if (leasPatched > 0)
                FlushInstructionCache(GetCurrentProcess(), oxrBase, UIntPtr.Zero);
        }

        private static void ApplyStrTargets(IntPtr modBase, List<StrTarget> targets, PoolCursor pool, bool allowLea, ref int ptrsPatched, ref int leasPatched)
        {
            long baseAddr = modBase.ToInt64();
            foreach (StrTarget st in targets)
            {
                IntPtr strAddr = new IntPtr(baseAddr + st.TargetRva);
                if (!VerifyCString(strAddr, st.OrigBytes))
                    continue;

                IntPtr ruPtr = pool.Write(st.RuBytes, false);
                if (ruPtr == IntPtr.Zero)
                    continue;

                for (int i = 0; i < st.PtrSlots.Length; i++)
                {
                    IntPtr slotAddr = new IntPtr(baseAddr + st.PtrSlots[i]);
                    if (Marshal.ReadIntPtr(slotAddr) == strAddr)
                    {
                        if (WritePointerProtected(slotAddr, ruPtr))
                            ptrsPatched++;
                    }
                }

                if (allowLea)
                {
                    for (int i = 0; i < st.LeaInstrs.Length; i++)
                    {
                        IntPtr instrAddr = new IntPtr(baseAddr + st.LeaInstrs[i]);
                        byte b0 = Marshal.ReadByte(instrAddr, 0);
                        byte b1 = Marshal.ReadByte(instrAddr, 1);
                        byte b2 = Marshal.ReadByte(instrAddr, 2);
                        if ((b0 == 0x48 || b0 == 0x4C) && b1 == 0x8D && (b2 & 0xC7) == 0x05)
                        {
                            int oldDisp = Marshal.ReadInt32(instrAddr, 3);
                            long curTarget = instrAddr.ToInt64() + 7L + oldDisp;
                            if (curTarget == strAddr.ToInt64())
                            {
                                long newRel = ruPtr.ToInt64() - (instrAddr.ToInt64() + 7L);
                                if (newRel >= int.MinValue && newRel <= int.MaxValue)
                                {
                                    if (WriteInt32ExecProtected(new IntPtr(instrAddr.ToInt64() + 3L), (int)newRel))
                                        leasPatched++;
                                }
                            }
                        }
                    }
                }
            }
        }

        public static int PatchDynamicTable(IntPtr modBase, int width, int keyCol, int patchCol, string anchor, Dictionary<string, IntPtr> dict, out IntPtr firstSlot, out IntPtr firstVal)
        {
            firstSlot = IntPtr.Zero;
            firstVal = IntPtr.Zero;
            if (modBase == IntPtr.Zero || dict == null || dict.Count == 0) return 0;

            long baseAddr = modBase.ToInt64();
            int peOff = Marshal.ReadInt32(modBase, 0x3C);
            if (peOff <= 0 || peOff > 0x1000) return 0;
            short numSec = Marshal.ReadInt16(modBase, peOff + 6);
            short optSize = Marshal.ReadInt16(modBase, peOff + 20);
            uint sizeOfImage = (uint)Marshal.ReadInt32(modBase, peOff + 24 + 56);
            long modEnd = baseAddr + sizeOfImage;
            int secOff = peOff + 24 + optSize;

            for (int s = 0; s < numSec; s++)
            {
                int o = secOff + s * 40;
                uint ch = (uint)Marshal.ReadInt32(modBase, o + 36);
                bool readable = (ch & 0x40000000u) != 0;
                bool exec = (ch & 0x20000000u) != 0;
                if (!readable || exec) continue;

                uint vsize = (uint)Marshal.ReadInt32(modBase, o + 8);
                uint va = (uint)Marshal.ReadInt32(modBase, o + 12);
                if (vsize < (uint)(width * 8)) continue;

                long secStart = baseAddr + va;
                long secLim = secStart + vsize - width * 8;
                for (long p = secStart; p <= secLim; p += 8)
                {
                    long keyPtr = Marshal.ReadIntPtr(new IntPtr(p + keyCol * 8)).ToInt64();
                    if (keyPtr < baseAddr || keyPtr >= modEnd) continue;
                    if (!MatchAsciiZ(new IntPtr(keyPtr), anchor)) continue;

                    int patched = 0;
                    long rowPtr = p;
                    for (int r = 0; r < 2048 && rowPtr <= secLim; r++, rowPtr += width * 8)
                    {
                        bool validRow = true;
                        for (int c = 0; c < width; c++)
                        {
                            long cp = Marshal.ReadIntPtr(new IntPtr(rowPtr + c * 8)).ToInt64();
                            if (cp < baseAddr || cp >= modEnd) { validRow = false; break; }
                        }
                        if (!validRow) break;

                        string key = ReadUtf8String(Marshal.ReadIntPtr(new IntPtr(rowPtr + keyCol * 8)), 512);
                        if (key == null) break;
                        IntPtr ruPtr;
                        if (dict.TryGetValue(key, out ruPtr))
                        {
                            IntPtr targetSlot = new IntPtr(rowPtr + patchCol * 8);
                            if (WritePointerProtected(targetSlot, ruPtr))
                            {
                                if (patched == 0) { firstSlot = targetSlot; firstVal = ruPtr; }
                                patched++;
                            }
                        }
                    }
                    if (patched > 0) return patched;
                }
            }
            return 0;
        }

        private static bool VerifyCString(IntPtr addr, byte[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                if (Marshal.ReadByte(addr, i) != expected[i])
                    return false;
            }
            return Marshal.ReadByte(addr, expected.Length) == 0;
        }

        private static bool MatchAsciiZ(IntPtr addr, string expected)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                if (Marshal.ReadByte(addr, i) != (byte)expected[i])
                    return false;
            }
            return Marshal.ReadByte(addr, expected.Length) == 0;
        }

        private static string ReadUtf8String(IntPtr addr, int maxBytes)
        {
            int len = 0;
            while (len < maxBytes && Marshal.ReadByte(addr, len) != 0) len++;
            if (len >= maxBytes) return null;
            if (len == 0) return string.Empty;
            byte[] buf = new byte[len];
            Marshal.Copy(addr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        private static bool WritePointerProtected(IntPtr slotAddr, IntPtr value)
        {
            uint oldP;
            if (!VirtualProtect(slotAddr, new UIntPtr(8), PAGE_READWRITE, out oldP))
                return false;
            Marshal.WriteIntPtr(slotAddr, value);
            uint dummy;
            VirtualProtect(slotAddr, new UIntPtr(8), oldP, out dummy);
            return true;
        }

        private static bool WriteInt32ExecProtected(IntPtr addr, int value)
        {
            uint oldP;
            if (!VirtualProtect(addr, new UIntPtr(4), PAGE_EXECUTE_READWRITE, out oldP))
                return false;
            Marshal.WriteInt32(addr, value);
            uint dummy;
            VirtualProtect(addr, new UIntPtr(4), oldP, out dummy);
            return true;
        }

        private static IntPtr AllocNearModule(IntPtr modBase, uint size)
        {
            long baseAddr = modBase.ToInt64();
            uint sizeOfImage = 0x05000000u;
            int peOff = Marshal.ReadInt32(modBase, 0x3C);
            if (peOff > 0 && peOff < 0x1000)
                sizeOfImage = (uint)Marshal.ReadInt32(modBase, peOff + 24 + 56);

            long mbiSize = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION));
            long highStart = (baseAddr + sizeOfImage + 0xFFFFL) & ~0xFFFFL;
            long maxDist = 0x60000000L;

            for (long cur = highStart; cur < baseAddr + maxDist; )
            {
                MEMORY_BASIC_INFORMATION mbi;
                if (VirtualQuery(new IntPtr(cur), out mbi, new UIntPtr((ulong)mbiSize)) == UIntPtr.Zero)
                    break;
                long regBase = mbi.BaseAddress.ToInt64();
                long regSize = (long)mbi.RegionSize.ToUInt64();
                if (mbi.State == MEM_FREE && regSize >= size)
                {
                    long aligned = (regBase + 0xFFFFL) & ~0xFFFFL;
                    if (aligned + size <= regBase + regSize && aligned - baseAddr < maxDist)
                    {
                        IntPtr mem = VirtualAlloc(new IntPtr(aligned), new UIntPtr(size), MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
                        if (mem != IntPtr.Zero) return mem;
                    }
                }
                long next = regBase + regSize;
                cur = next > cur ? next : cur + 0x10000L;
            }

            for (long cur = (baseAddr - 0x10000L) & ~0xFFFFL; cur > 0x10000000L && baseAddr - cur < maxDist; cur -= 0x10000L)
            {
                MEMORY_BASIC_INFORMATION mbi;
                if (VirtualQuery(new IntPtr(cur), out mbi, new UIntPtr((ulong)mbiSize)) == UIntPtr.Zero)
                    break;
                if (mbi.State == MEM_FREE && (long)mbi.RegionSize.ToUInt64() >= size)
                {
                    IntPtr mem = VirtualAlloc(new IntPtr(cur), new UIntPtr(size), MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
                    if (mem != IntPtr.Zero) return mem;
                }
            }
            return IntPtr.Zero;
        }
    }

    // ========================================================================================================
    // 120Hz 3D VOLUMETRIC MULTI-COLOR VR BULLET TRACERS + ZERO 0/0 MK2 AMMO GUARD
    // ========================================================================================================
    public sealed class VrTracerAndAmmoManager
    {
        public static readonly string[] ColorNames = new string[]
        {
            "Зелёный",
            "Красный",
            "Жёлтый",
            "Голубой",
            "Оранжевый",
            "Фиолетовый",
            "Синий",
            "Розовый",
            "Белый",
            "Радуга",
            "Выкл"
        };

        private static readonly int[,] ColorRgb = new int[,]
        {
            {  40, 255,  85 }, // 0: Зелёный (default)
            { 255,  45,  45 }, // 1: Красный
            { 255, 225,  45 }, // 2: Жёлтый
            {  40, 235, 255 }, // 3: Голубой
            { 255, 135,  25 }, // 4: Оранжевый
            { 215,  55, 255 }, // 5: Фиолетовый
            {  55, 115, 255 }, // 6: Синий
            { 255,  65, 185 }, // 7: Розовый
            { 255, 255, 255 }, // 8: Белый
            {  40, 255,  85 }, // 9: Радуга (cycled per shot)
            {   0,   0,   0 }  // 10: Выкл
        };

        private struct TracerBolt
        {
            public bool Active;
            public int ObjHandle;
            public Vector3 Start;
            public Vector3 Dir;
            public float Qx, Qy, Qz, Qw;
            public float TotalDist;
            public float TravelDist;
            public float Speed;
            public int SpawnTick;
        }

        private const int MaxBolts = 16;
        private readonly TracerBolt[] _bolts = new TracerBolt[MaxBolts];
        private readonly int[] _boltModelHashes = new int[9];
        private bool _modelsInitialized;
        private int _nextBoltSlot;
        private int _rainbowCounter;
        private int _colorIndex;
        private uint _prevWeapHash;
        private int _prevClipAmmo = -1;
        private int _lastShotSpawnTick;
        private Vector3 _lastImpactCoord;
        private bool _mgReloadArmed = true;
        private bool _prevPadB;
        private bool _prevTrigPressed;
        private int _nextModelReqTick;

        public void Initialize()
        {
            _colorIndex = 0; // Default: Green
            try
            {
                string dir = VrInputFix.GetGtaDocsDir();
                if (dir != null)
                {
                    string cfg = Path.Combine(dir, "vr_tracer_color.txt");
                    if (File.Exists(cfg))
                    {
                        int parsed;
                        if (int.TryParse(File.ReadAllText(cfg).Trim(), out parsed) && parsed >= 0 && parsed < ColorNames.Length)
                            _colorIndex = parsed;
                    }
                }
            }
            catch { }
            VrRussianMenuPatch.SetTracerColorIndex(_colorIndex);
        }

        public void Cleanup()
        {
            for (int i = 0; i < MaxBolts; i++)
            {
                DeleteBoltObject(ref _bolts[i]);
            }
        }

        private static void DeleteBoltObject(ref TracerBolt b)
        {
            b.Active = false;
            if (b.ObjHandle != 0)
            {
                try
                {
                    if (Function.Call<bool>(Hash.DOES_ENTITY_EXIST, b.ObjHandle))
                    {
                        Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, b.ObjHandle, true, true);
                        OutputArgument arg = new OutputArgument(b.ObjHandle);
                        Function.Call(Hash.DELETE_OBJECT, arg);
                    }
                }
                catch { }
                b.ObjHandle = 0;
            }
        }

        public void SyncTrainerLabel()
        {
            VrRussianMenuPatch.SetTracerColorIndex(_colorIndex);
        }

        private void SaveColorConfig()
        {
            try
            {
                string dir = VrInputFix.GetGtaDocsDir();
                if (dir != null && Directory.Exists(dir))
                {
                    File.WriteAllText(Path.Combine(dir, "vr_tracer_color.txt"), _colorIndex.ToString());
                }
            }
            catch { }
        }

        private void EnsureTracerModelsRequested(int tickNow)
        {
            if (!_modelsInitialized)
            {
                for (int i = 0; i < 9; i++)
                    _boltModelHashes[i] = Function.Call<int>(Hash.GET_HASH_KEY, "w_vr_tracer_bolt_" + (i + 1));
                _modelsInitialized = true;
            }
            if (_colorIndex == 10) return;
            if (tickNow - _nextModelReqTick >= 0)
            {
                _nextModelReqTick = tickNow + 1500;
                if (_colorIndex == 9)
                {
                    for (int i = 0; i < 8; i++)
                        Function.Call(Hash.REQUEST_MODEL, _boltModelHashes[i]);
                }
                else if (_colorIndex >= 0 && _colorIndex < 9)
                {
                    Function.Call(Hash.REQUEST_MODEL, _boltModelHashes[_colorIndex]);
                }
            }
        }

        public void Update(int ped, int tickNow)
        {
            // 1. Handle Trainer "Цвет трассеров" spinner input
            int act = VrRussianMenuPatch.ConsumeTracerAction();
            if (act != 0)
            {
                if (act == 2)
                    _colorIndex = (_colorIndex + ColorNames.Length - 1) % ColorNames.Length;
                else
                    _colorIndex = (_colorIndex + 1) % ColorNames.Length;

                VrRussianMenuPatch.SetTracerColorIndex(_colorIndex);
                SaveColorConfig();
                _nextModelReqTick = tickNow;
                VrInputFix.ShowHudNotification("~g~Цвет трассеров:~s~ " + ColorNames[_colorIndex]);
            }

            EnsureTracerModelsRequested(tickNow);

            bool padA, padB, padX, padY;
            int rawRT;
            VrRussianMenuPatch.ReadRawControllerState(out padA, out padB, out padX, out padY, out rawRT);
            bool trigPressed = (rawRT >= 180);
            bool justTrig = trigPressed && !_prevTrigPressed;
            _prevTrigPressed = trigPressed;

            OutputArgument curWeapArg = new OutputArgument();
            Function.Call<bool>(Hash.GET_CURRENT_PED_WEAPON, ped, curWeapArg, true);
            uint curWeap = unchecked((uint)curWeapArg.GetResult<int>());

            uint weapGrp;
            bool isBulletGun = IsBulletFirearm(curWeap, out weapGrp);
            if (isBulletGun)
            {
                int wInt = unchecked((int)curWeap);
                int ammo = Function.Call<int>(Hash.GET_AMMO_IN_PED_WEAPON, ped, wInt);
                OutputArgument clipArg = new OutputArgument();
                bool hasClip = Function.Call<bool>(Hash.GET_AMMO_IN_CLIP, ped, wInt, clipArg);
                int clipNow = hasClip ? clipArg.GetResult<int>() : -1;

                // Safe 0/0 guard: ONLY refill reserve ammo when reserve is literally 0 (NEVER when -1 = InfiniteAmmo, NEVER force SET_CURRENT_PED_WEAPON!)
                if (ammo == 0)
                {
                    Function.Call(Hash.ADD_AMMO_TO_PED, ped, wInt, 9999);
                    if (clipNow == 0)
                    {
                        int maxClipInit = Function.Call<int>(Hash.GET_MAX_AMMO_IN_CLIP, ped, wInt, true);
                        if (maxClipInit > 0)
                            Function.Call(Hash.SET_AMMO_IN_CLIP, ped, wInt, maxClipInit);
                        clipNow = maxClipInit;
                    }
                }

                // Physical Left-Hand VR Reload + B-Button Reload for Machine Guns (MG42 / GROUP_MG = 0x451B04BC)!
                if (weapGrp == 0x451B04BCu)
                {
                    UpdateMachineGunVrReload(ped, wInt, padB, ref clipNow);
                }

                // 4-Way VR Shot Detection (works with realistic reload, Infinite Ammo, No Reload, AND sky shots!)
                bool shotDetected = Function.Call<bool>(Hash.IS_PED_SHOOTING, ped);
                if (!shotDetected && curWeap == _prevWeapHash && _prevClipAmmo > 0 && clipNow >= 0 && clipNow < _prevClipAmmo)
                {
                    shotDetected = true;
                }
                if (!shotDetected)
                {
                    OutputArgument impTestArg = new OutputArgument();
                    if (Function.Call<bool>(Hash.GET_PED_LAST_WEAPON_IMPACT_COORD, ped, impTestArg))
                    {
                        Vector3 impNow = impTestArg.GetResult<Vector3>();
                        if (impNow != Vector3.Zero && (impNow - _lastImpactCoord).LengthSquared() > 0.0020f)
                        {
                            _lastImpactCoord = impNow;
                            if (curWeap == _prevWeapHash)
                                shotDetected = true;
                        }
                    }
                }
                if (!shotDetected && clipNow != 0 &&
                    !Function.Call<bool>(Hash.IS_PAUSE_MENU_ACTIVE) &&
                    !VrRussianMenuPatch.IsTrainerMenuOpen() &&
                    !Function.Call<bool>(Hash.IS_HUD_COMPONENT_ACTIVE, 19) &&
                    !Function.Call<bool>(Hash.IS_PED_IN_ANY_VEHICLE, ped, false))
                {
                    int weapEntCheck = Function.Call<int>(Hash.GET_CURRENT_PED_WEAPON_ENTITY_INDEX, ped, 0);
                    if (weapEntCheck != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, weapEntCheck))
                    {
                        if (justTrig)
                        {
                            shotDetected = true;
                        }
                        else if (trigPressed && IsFullAutoFirearm(curWeap, weapGrp) && (tickNow - _lastShotSpawnTick >= 88))
                        {
                            shotDetected = true;
                        }
                    }
                }

                if (_colorIndex != 10 && shotDetected && (tickNow - _lastShotSpawnTick >= 35))
                {
                    _lastShotSpawnTick = tickNow;
                    SpawnTracerForShot(ped, tickNow);
                }

                _prevWeapHash = curWeap;
                _prevClipAmmo = clipNow;
            }
            else
            {
                _prevWeapHash = curWeap;
                _prevClipAmmo = -1;
            }

            // Advance active 3D Stereo RAGE CObject Tracer Bolts (rendered natively in BOTH Quest 3 OpenXR eyes at 120 Hz!)
            float dt = Function.Call<float>(Hash.GET_FRAME_TIME);
            if (dt <= 0.0005f || dt > 0.1f) dt = 0.00833f;
            AdvanceActiveBolts(dt, tickNow);
        }

        private static bool IsFullAutoFirearm(uint wHash, uint grp)
        {
            if (grp == 0xC6E9A5C5u /*SMG*/ || grp == 0x39D5C192u /*RIFLE*/ || grp == 0x451B04BCu /*MG*/ || wHash == 0x42BF8A85u /*MINIGUN*/)
                return true;
            if (wHash == 0x22D8FE39u /*APPISTOL / Glock 18C*/ || wHash == 0xE284C527u /*ASSAULTSHOTGUN*/ || wHash == 0x12E82D3Du /*AUTOSHOTGUN*/)
                return true;
            return false;
        }

        private void UpdateMachineGunVrReload(int ped, int wInt, bool padB, ref int clipNow)
        {
            int maxClip = Function.Call<int>(Hash.GET_MAX_AMMO_IN_CLIP, ped, wInt, true);
            if (maxClip <= 0 || clipNow < 0 || clipNow >= maxClip)
                return;

            bool triggerReload = false;

            bool justB = padB && !_prevPadB;
            _prevPadB = padB;
            if (justB && !Function.Call<bool>(Hash.IS_PAUSE_MENU_ACTIVE) && !VrRussianMenuPatch.IsTrainerMenuOpen() && !Function.Call<bool>(Hash.IS_HUD_COMPONENT_ACTIVE, 19))
            {
                triggerReload = true;
            }

            int weapEnt = Function.Call<int>(Hash.GET_CURRENT_PED_WEAPON_ENTITY_INDEX, ped, 0);
            int lHandBone = Function.Call<int>(Hash.GET_PED_BONE_INDEX, ped, 18905);
            if (weapEnt != 0 && lHandBone >= 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, weapEnt))
            {
                Vector3 lHandPos = Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, ped, lHandBone);
                int clipBone = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, weapEnt, "wapclip");
                Vector3 magPos = (clipBone >= 0)
                    ? Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, weapEnt, clipBone)
                    : Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, weapEnt, true);

                float dist = (lHandPos - magPos).Length();
                if (dist > 0.25f)
                {
                    _mgReloadArmed = true;
                }
                else if (_mgReloadArmed && dist < 0.185f)
                {
                    _mgReloadArmed = false;
                    triggerReload = true;
                }
            }

            if (triggerReload)
            {
                Function.Call(Hash.ADD_AMMO_TO_PED, ped, wInt, maxClip);
                Function.Call(Hash.SET_AMMO_IN_CLIP, ped, wInt, maxClip);
                clipNow = maxClip;
                Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "WEAPON_SELECT_ARMOR", "HUD_AMMO_SHOP_SOUNDSET", true);
            }
        }

        private static bool IsBulletFirearm(uint wHash, out uint grp)
        {
            grp = 0;
            if (wHash == 0 || wHash == 0xA2719263u /*UNARMED*/ ||
                wHash == 0x3656C8C1u /*STUNGUN*/ || wHash == 0x45CD9CF3u /*STUNGUN_MP*/ ||
                wHash == 0x47757124u /*FLAREGUN*/ || wHash == 0xAF3696A1u /*RAYPISTOL*/ ||
                wHash == 0x476BF155u /*RAYCARBINE*/ || wHash == 0xB62D1F67u /*RAYMINIGUN*/)
            {
                return false;
            }

            grp = unchecked((uint)Function.Call<int>(Hash.GET_WEAPONTYPE_GROUP, unchecked((int)wHash)));
            return grp == 0x18D5FA97u ||
                   grp == 0xC6E9A5C5u ||
                   grp == 0x39D5C192u ||
                   grp == 0x451B04BCu ||
                   grp == 0x33431399u ||
                   grp == 0xB7BBD827u ||
                   wHash == 0x42BF8A85u;
        }

        private static void ComputePlusXToDirQuat(Vector3 d, out float qx, out float qy, out float qz, out float qw)
        {
            if (d.X > -0.9999f)
            {
                qx = 0.0f;
                qy = -d.Z;
                qz = d.Y;
                qw = 1.0f + d.X;
                float inv = 1.0f / (float)Math.Sqrt(qy * qy + qz * qz + qw * qw);
                qy *= inv;
                qz *= inv;
                qw *= inv;
            }
            else
            {
                qx = 0.0f;
                qy = 0.0f;
                qz = 1.0f;
                qw = 0.0f;
            }
        }

        private void SpawnTracerForShot(int ped, int tickNow)
        {
            int weapEnt = Function.Call<int>(Hash.GET_CURRENT_PED_WEAPON_ENTITY_INDEX, ped, 0);
            Vector3 muzzlePos;
            Vector3 barrelDir;

            if (weapEnt != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, weapEnt))
            {
                int muzBone = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, weapEnt, "gun_muzzle");
                int rootBone = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, weapEnt, "gun_root");

                Vector3 p0 = (rootBone >= 0)
                    ? Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, weapEnt, rootBone)
                    : Function.Call<Vector3>(Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS, weapEnt, 0.0f, 0.0f, 0.03f);

                muzzlePos = (muzBone >= 0)
                    ? Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, weapEnt, muzBone)
                    : Function.Call<Vector3>(Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS, weapEnt, 0.48f, 0.0f, 0.03f);

                Vector3 diff = muzzlePos - p0;
                if (diff.LengthSquared() > 0.0004f)
                {
                    barrelDir = diff;
                    barrelDir.Normalize();
                }
                else
                {
                    Vector3 f1 = Function.Call<Vector3>(Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS, weapEnt, 1.0f, 0.0f, 0.0f);
                    Vector3 f0 = Function.Call<Vector3>(Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS, weapEnt, 0.0f, 0.0f, 0.0f);
                    barrelDir = f1 - f0;
                    barrelDir.Normalize();
                }
            }
            else
            {
                int handBone = Function.Call<int>(Hash.GET_PED_BONE_INDEX, ped, 57005);
                muzzlePos = Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, ped, handBone);
                barrelDir = Function.Call<Vector3>(Hash.GET_ENTITY_FORWARD_VECTOR, ped);
            }

            if (barrelDir.LengthSquared() < 0.1f)
                return;

            float totalDist = 420.0f;
            Vector3 finalDir = barrelDir;

            OutputArgument impArg = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_PED_LAST_WEAPON_IMPACT_COORD, ped, impArg))
            {
                Vector3 imp = impArg.GetResult<Vector3>();
                _lastImpactCoord = imp;
                Vector3 toImp = imp - muzzlePos;
                float impLen = toImp.Length();
                if (impLen > 2.6f && impLen < 950.0f)
                {
                    Vector3 impDir = toImp * (1.0f / impLen);
                    if (Vector3.Dot(impDir, barrelDir) > 0.85f)
                    {
                        finalDir = impDir;
                        totalDist = impLen;
                    }
                }
            }

            int cIdx = (_colorIndex == 9) ? ((_rainbowCounter++) % 8) : _colorIndex;
            if (cIdx < 0 || cIdx >= 9) return;
            int mdlHash = _boltModelHashes[cIdx];
            Function.Call(Hash.REQUEST_MODEL, mdlHash);
            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, mdlHash))
                return;

            float qx, qy, qz, qw;
            ComputePlusXToDirQuat(finalDir, out qx, out qy, out qz, out qw);

            int slot = _nextBoltSlot;
            _nextBoltSlot = (_nextBoltSlot + 1) % MaxBolts;
            DeleteBoltObject(ref _bolts[slot]);

            // Start bolt head 2.5m ahead of muzzle so its -2.4m..0.0m plasma body emerges right out of the barrel!
            Vector3 startOrigin = muzzlePos + finalDir * 2.55f;
            int obj = Function.Call<int>(Hash.CREATE_OBJECT_NO_OFFSET, mdlHash, startOrigin.X, startOrigin.Y, startOrigin.Z, false, false, false);
            if (obj == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, obj))
                return;

            Function.Call(Hash.SET_ENTITY_COLLISION, obj, false, false);
            Function.Call(Hash.SET_ENTITY_COMPLETELY_DISABLE_COLLISION, obj, false, false);
            Function.Call(Hash.SET_ENTITY_RECORDS_COLLISIONS, obj, false);
            Function.Call(Hash.FREEZE_ENTITY_POSITION, obj, true);
            Function.Call(Hash.SET_ENTITY_LOD_DIST, obj, 500);
            Function.Call(Hash.SET_ENTITY_QUATERNION, obj, qx, qy, qz, qw);

            _bolts[slot] = new TracerBolt
            {
                Active = true,
                ObjHandle = obj,
                Start = startOrigin,
                Dir = finalDir,
                Qx = qx, Qy = qy, Qz = qz, Qw = qw,
                TotalDist = Math.Max(4.0f, totalDist - 2.55f),
                TravelDist = 0.0f,
                Speed = 195.0f,
                SpawnTick = tickNow
            };
        }

        private void AdvanceActiveBolts(float dt, int tickNow)
        {
            for (int i = 0; i < MaxBolts; i++)
            {
                if (!_bolts[i].Active) continue;

                if (_bolts[i].ObjHandle == 0 ||
                    !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, _bolts[i].ObjHandle) ||
                    (tickNow - _bolts[i].SpawnTick > 2200))
                {
                    DeleteBoltObject(ref _bolts[i]);
                    continue;
                }

                float nextDist = _bolts[i].TravelDist + _bolts[i].Speed * dt;
                _bolts[i].TravelDist = nextDist;

                if (nextDist >= _bolts[i].TotalDist)
                {
                    DeleteBoltObject(ref _bolts[i]);
                    continue;
                }

                Vector3 pos = _bolts[i].Start + _bolts[i].Dir * nextDist;
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, _bolts[i].ObjHandle, pos.X, pos.Y, pos.Z, false, false, false);
                Function.Call(Hash.SET_ENTITY_QUATERNION, _bolts[i].ObjHandle, _bolts[i].Qx, _bolts[i].Qy, _bolts[i].Qz, _bolts[i].Qw);
            }
        }
    }

    // ========================================================================================================
    // AUTOMATIC MAX TACTICAL ATTACHMENTS + VARIED DISTINCT SKINS/TINTS APPLIER FOR USER'S SAVE
    // ========================================================================================================
    public sealed class VrMaxLoadoutManager
    {
        private struct WeaponSpec
        {
            public string Name;
            public string CompPrefix;
            public bool IsSniper;
            public bool IsMk2WithCamo;
            public bool IsCustomModelNoVarmod;

            public WeaponSpec(string name, string prefix, bool sniper, bool mk2Camo, bool customNoVarmod)
            {
                Name = name;
                CompPrefix = prefix;
                IsSniper = sniper;
                IsMk2WithCamo = mk2Camo;
                IsCustomModelNoVarmod = customNoVarmod;
            }
        }

        private static readonly WeaponSpec[] AllFirearms = new WeaponSpec[]
        {
            // Assault Rifles (including #15 WEAPON_STRICKLER!)
            new WeaponSpec("WEAPON_CARBINERIFLE",       "CARBINERIFLE",       false, false, true),
            new WeaponSpec("WEAPON_CARBINERIFLE_MK2",   "CARBINERIFLE_MK2",   false, true,  false),
            new WeaponSpec("WEAPON_ASSAULTRIFLE",       "ASSAULTRIFLE",       false, false, true),
            new WeaponSpec("WEAPON_ASSAULTRIFLE_MK2",   "ASSAULTRIFLE_MK2",   false, false, true),
            new WeaponSpec("WEAPON_SPECIALCARBINE",     "SPECIALCARBINE",     false, false, false),
            new WeaponSpec("WEAPON_SPECIALCARBINE_MK2", "SPECIALCARBINE_MK2", false, true,  false),
            new WeaponSpec("WEAPON_BULLPUPRIFLE",       "BULLPUPRIFLE",       false, false, false),
            new WeaponSpec("WEAPON_BULLPUPRIFLE_MK2",   "BULLPUPRIFLE_MK2",   false, true,  false),
            new WeaponSpec("WEAPON_ADVANCEDRIFLE",      "ADVANCEDRIFLE",      false, false, false),
            new WeaponSpec("WEAPON_COMPACTRIFLE",       "COMPACTRIFLE",       false, false, false),
            new WeaponSpec("WEAPON_MILITARYRIFLE",      "MILITARYRIFLE",      false, false, false),
            new WeaponSpec("WEAPON_HEAVYRIFLE",         "HEAVYRIFLE",         false, false, false),
            new WeaponSpec("WEAPON_TACTICALRIFLE",      "TACTICALRIFLE",      false, false, false),
            new WeaponSpec("WEAPON_BATTLERIFLE",        "BATTLERIFLE",        false, false, false),
            new WeaponSpec("WEAPON_STRICKLER",          "STRICKLER",          false, false, true),

            // Submachine Guns
            new WeaponSpec("WEAPON_SMG",                "SMG",                false, false, true),
            new WeaponSpec("WEAPON_SMG_MK2",            "SMG_MK2",            false, true,  false),
            new WeaponSpec("WEAPON_MICROSMG",           "MICROSMG",           false, false, false),
            new WeaponSpec("WEAPON_ASSAULTSMG",         "ASSAULTSMG",         false, false, true),
            new WeaponSpec("WEAPON_COMBATPDW",          "COMBATPDW",          false, false, true),
            new WeaponSpec("WEAPON_MACHINEPISTOL",      "MACHINEPISTOL",      false, false, false),
            new WeaponSpec("WEAPON_MINISMG",            "MINISMG",            false, false, false),
            new WeaponSpec("WEAPON_TECPISTOL",          "TECPISTOL",          false, false, false),

            // Machine Guns
            new WeaponSpec("WEAPON_MG",                 "MG",                 false, false, true),
            new WeaponSpec("WEAPON_COMBATMG",           "COMBATMG",           false, false, true),
            new WeaponSpec("WEAPON_COMBATMG_MK2",       "COMBATMG_MK2",       false, true,  false),
            new WeaponSpec("WEAPON_GUSENBERG",          "GUSENBERG",          false, false, false),

            // Pistols
            new WeaponSpec("WEAPON_APPISTOL",           "APPISTOL",           false, false, true),
            new WeaponSpec("WEAPON_PISTOL",             "PISTOL",             false, false, false),
            new WeaponSpec("WEAPON_PISTOL_MK2",         "PISTOL_MK2",         false, false, true),
            new WeaponSpec("WEAPON_COMBATPISTOL",       "COMBATPISTOL",       false, false, false),
            new WeaponSpec("WEAPON_PISTOL50",           "PISTOL50",           false, false, false),
            new WeaponSpec("WEAPON_SNSPISTOL",          "SNSPISTOL",          false, false, true),
            new WeaponSpec("WEAPON_SNSPISTOL_MK2",      "SNSPISTOL_MK2",      false, true,  false),
            new WeaponSpec("WEAPON_HEAVYPISTOL",        "HEAVYPISTOL",        false, false, false),
            new WeaponSpec("WEAPON_VINTAGEPISTOL",      "VINTAGEPISTOL",      false, false, false),
            new WeaponSpec("WEAPON_MARKSMANPISTOL",     "MARKSMANPISTOL",     false, false, false),
            new WeaponSpec("WEAPON_REVOLVER",           "REVOLVER",           false, false, false),
            new WeaponSpec("WEAPON_REVOLVER_MK2",       "REVOLVER_MK2",       false, true,  false),
            new WeaponSpec("WEAPON_DOUBLEACTION",       "DOUBLEACTION",       false, false, false),
            new WeaponSpec("WEAPON_CERAMICPISTOL",      "CERAMICPISTOL",      false, false, false),
            new WeaponSpec("WEAPON_NAVYREVOLVER",       "NAVYREVOLVER",       false, false, false),
            new WeaponSpec("WEAPON_GADGETPISTOL",       "GADGETPISTOL",       false, false, false),
            new WeaponSpec("WEAPON_PISTOLXM3",          "PISTOLXM3",          false, false, false),

            // Shotguns
            new WeaponSpec("WEAPON_PUMPSHOTGUN",        "PUMPSHOTGUN",        false, false, false),
            new WeaponSpec("WEAPON_PUMPSHOTGUN_MK2",    "PUMPSHOTGUN_MK2",    false, true,  false),
            new WeaponSpec("WEAPON_SAWNOFFSHOTGUN",     "SAWNOFFSHOTGUN",     false, false, false),
            new WeaponSpec("WEAPON_ASSAULTSHOTGUN",     "ASSAULTSHOTGUN",     false, false, false),
            new WeaponSpec("WEAPON_BULLPUPSHOTGUN",     "BULLPUPSHOTGUN",     false, false, false),
            new WeaponSpec("WEAPON_HEAVYSHOTGUN",       "HEAVYSHOTGUN",       false, false, true),
            new WeaponSpec("WEAPON_DBSHOTGUN",          "DBSHOTGUN",          false, false, false),
            new WeaponSpec("WEAPON_AUTOSHOTGUN",        "AUTOSHOTGUN",        false, false, false),
            new WeaponSpec("WEAPON_COMBATSHOTGUN",      "COMBATSHOTGUN",      false, false, false),

            // Sniper Rifles (equipped with 3D Mil-Dot Optical Scopes!)
            new WeaponSpec("WEAPON_SNIPERRIFLE",        "SNIPERRIFLE",        true,  false, false),
            new WeaponSpec("WEAPON_HEAVYSNIPER",        "HEAVYSNIPER",        true,  false, false),
            new WeaponSpec("WEAPON_HEAVYSNIPER_MK2",    "HEAVYSNIPER_MK2",    true,  true,  false),
            new WeaponSpec("WEAPON_MARKSMANRIFLE",      "MARKSMANRIFLE",      true,  false, false),
            new WeaponSpec("WEAPON_MARKSMANRIFLE_MK2",  "MARKSMANRIFLE_MK2",  true,  true,  false),
            new WeaponSpec("WEAPON_PRECISIONRIFLE",     "PRECISIONRIFLE",     true,  false, false)
        };

        // Priority-ordered 3D Collimator / Holo / ACOG Sight candidates (iron sights excluded!)
        private static readonly string[] HoloSightCandidates = new string[]
        {
            "COMPONENT_AT_SIGHTS",
            "COMPONENT_AT_SIGHTS_SMG",
            "COMPONENT_STRICKLER_SIGHT",
            "COMPONENT_AT_SCOPE_MACRO",
            "COMPONENT_AT_SCOPE_MACRO_02",
            "COMPONENT_AT_SCOPE_MACRO_MK2",
            "COMPONENT_AT_SCOPE_MACRO_02_MK2",
            "COMPONENT_AT_SCOPE_MACRO_02_SMG_MK2",
            "COMPONENT_AT_SCOPE_SMALL",
            "COMPONENT_AT_SCOPE_SMALL_02",
            "COMPONENT_AT_SCOPE_SMALL_MK2",
            "COMPONENT_AT_SCOPE_SMALL_SMG_MK2",
            "COMPONENT_AT_SCOPE_MEDIUM",
            "COMPONENT_AT_SCOPE_MEDIUM_MK2",
            "COMPONENT_AT_PI_RAIL",
            "COMPONENT_AT_PI_RAIL_02"
        };

        // Priority-ordered Optical Scope candidates for Sniper Rifles (3D Mil-Dot Optical Scope first!)
        private static readonly string[] SniperScopeCandidates = new string[]
        {
            "COMPONENT_AT_SCOPE_MAX",
            "COMPONENT_AT_SCOPE_LARGE_MK2",
            "COMPONENT_AT_SCOPE_LARGE",
            "COMPONENT_AT_SCOPE_LARGE_FIXED_ZOOM_MK2",
            "COMPONENT_AT_SCOPE_LARGE_FIXED_ZOOM",
            "COMPONENT_AT_SCOPE_MEDIUM_MK2",
            "COMPONENT_AT_SCOPE_MEDIUM"
        };

        private static readonly string[] FlashlightCandidates = new string[]
        {
            "COMPONENT_AT_AR_FLSH",
            "COMPONENT_AT_AR_FLSH_REH",
            "COMPONENT_STRICKLER_FLSH",
            "COMPONENT_AT_PI_FLSH",
            "COMPONENT_AT_PI_FLSH_02",
            "COMPONENT_AT_PI_FLSH_03"
        };

        private static readonly string[] GripCandidates = new string[]
        {
            "COMPONENT_AT_AR_AFGRIP_02",
            "COMPONENT_AT_AR_AFGRIP"
        };

        private static readonly string[] HeavyBarrelCandidates = new string[]
        {
            "COMPONENT_AT_CR_BARREL_02",
            "COMPONENT_AT_AR_BARREL_02",
            "COMPONENT_AT_SC_BARREL_02",
            "COMPONENT_AT_BP_BARREL_02",
            "COMPONENT_AT_SB_BARREL_02",
            "COMPONENT_AT_MG_BARREL_02",
            "COMPONENT_AT_MRFL_BARREL_02",
            "COMPONENT_AT_SR_BARREL_02"
        };

        private static readonly string[] SuppressorAndMuzzleCandidates = new string[]
        {
            "COMPONENT_AT_AR_SUPP_02",
            "COMPONENT_AT_AR_SUPP",
            "COMPONENT_AT_PI_SUPP",
            "COMPONENT_AT_PI_SUPP_02",
            "COMPONENT_AT_SR_SUPP_03",
            "COMPONENT_AT_SR_SUPP",
            "COMPONENT_AT_MUZZLE_04",
            "COMPONENT_AT_MUZZLE_02",
            "COMPONENT_AT_MUZZLE_06",
            "COMPONENT_AT_MUZZLE_01",
            "COMPONENT_AT_PI_COMP",
            "COMPONENT_AT_PI_COMP_02",
            "COMPONENT_AT_PI_COMP_03"
        };

        private static readonly int[] VanillaVariedTints = new int[] { 1, 4, 5, 6, 7, 2, 3 };
        private static readonly int[] CustomModelVariedTints = new int[] { 4, 1, 5, 7, 6, 0 };
        private static readonly int[] Mk2VariedBaseTints = new int[] { 23, 13, 21, 17, 29, 25, 30, 31, 9, 15, 19, 27 };

        private int _configuredPed;
        private int _configuredModel;
        private int _readySinceTick;
        private bool _wasFadedOut;

        public void Update(int ped, int tickNow)
        {
            if (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) || Function.Call<bool>(Hash.GET_IS_LOADING_SCREEN_ACTIVE))
            {
                _wasFadedOut = true;
                _readySinceTick = 0;
                return;
            }

            if (!Function.Call<bool>(Hash.IS_SCREEN_FADED_IN) ||
                Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, ped, true))
            {
                _readySinceTick = 0;
                return;
            }

            int pedModel = Function.Call<int>(Hash.GET_ENTITY_MODEL, ped);
            bool needsApply = (ped != _configuredPed) || (pedModel != _configuredModel);

            if (!needsApply && _wasFadedOut)
            {
                _wasFadedOut = false;
                int crMk2 = Function.Call<int>(Hash.GET_HASH_KEY, "WEAPON_CARBINERIFLE_MK2");
                int holo = Function.Call<int>(Hash.GET_HASH_KEY, "COMPONENT_AT_SIGHTS");
                if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, ped, crMk2, holo))
                    needsApply = true;
            }

            if (!needsApply)
                return;

            if (_readySinceTick == 0)
            {
                _readySinceTick = tickNow;
                return;
            }

            if (tickNow - _readySinceTick < 1500)
                return;

            _configuredPed = ped;
            _configuredModel = pedModel;
            _wasFadedOut = false;

            ApplyMaxAttachmentsAndVariedSkins(ped);
        }

        private static void ApplyMaxAttachmentsAndVariedSkins(int ped)
        {
            OutputArgument curWeapArg = new OutputArgument();
            Function.Call<bool>(Hash.GET_CURRENT_PED_WEAPON, ped, curWeapArg, true);
            int savedHeldWeap = curWeapArg.GetResult<int>();

            int mk2Idx = 0;
            int vanIdx = 0;
            int custIdx = 0;

            for (int i = 0; i < AllFirearms.Length; i++)
            {
                WeaponSpec spec = AllFirearms[i];
                int wHash = Function.Call<int>(Hash.GET_HASH_KEY, spec.Name);
                if (wHash == 0) continue;

                if (!Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, ped, wHash, false))
                {
                    Function.Call(Hash.GIVE_WEAPON_TO_PED, ped, wHash, 9999, false, false);
                }
                Function.Call(Hash.SET_PED_AMMO, ped, wHash, 9999, false);

                // 1. Magazine (compact CLIP_01 on MG42; Drum CLIP_03 -> Extended CLIP_02 -> CLIP_01 on all other weapons)
                string[] magCandidates = (spec.CompPrefix == "MG")
                    ? new string[] { "COMPONENT_MG_CLIP_01" }
                    : new string[]
                    {
                        "COMPONENT_" + spec.CompPrefix + "_CLIP_03",
                        "COMPONENT_" + spec.CompPrefix + "_CLIP_02",
                        "COMPONENT_" + spec.CompPrefix + "_CLIP_01"
                    };
                TryEquipFirstValid(ped, wHash, magCandidates);

                // 2. Clear any conflicting iron/secondary scopes first, then equip 3D Optical Scope (Snipers) or 3D Green Holo/Collimator!
                string[] sightList = spec.IsSniper ? SniperScopeCandidates : HoloSightCandidates;
                ClearOtherValidComponents(ped, wHash, sightList);
                int iron1 = Function.Call<int>(Hash.GET_HASH_KEY, "COMPONENT_HEAVYRIFLE_SIGHT_01");
                int iron2 = Function.Call<int>(Hash.GET_HASH_KEY, "COMPONENT_MILITARYRIFLE_SIGHT_01");
                if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, ped, wHash, iron1))
                    Function.Call(Hash.REMOVE_WEAPON_COMPONENT_FROM_PED, ped, wHash, iron1);
                if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, ped, wHash, iron2))
                    Function.Call(Hash.REMOVE_WEAPON_COMPONENT_FROM_PED, ped, wHash, iron2);
                TryEquipFirstValid(ped, wHash, sightList);

                // 3. Tactical Flashlight / Laser
                TryEquipFirstValid(ped, wHash, FlashlightCandidates);

                // 4. Tactical Foregrip
                TryEquipFirstValid(ped, wHash, GripCandidates);

                // 5. Heavy Barrel (Mk2)
                TryEquipFirstValid(ped, wHash, HeavyBarrelCandidates);

                // 6. Suppressor or Tactical Muzzle Brake / Compensator
                TryEquipFirstValid(ped, wHash, SuppressorAndMuzzleCandidates);

                // 7. Distinct Varied Skins, Camos & Tints per weapon (clearing any saved _VARMOD_LUXE/_LOWRIDER scope swaps!)
                string[] varmodToClear = new string[]
                {
                    "COMPONENT_" + spec.CompPrefix + "_VARMOD_LUXE",
                    "COMPONENT_" + spec.CompPrefix + "_VARMOD_LOWRIDER",
                    "COMPONENT_" + spec.CompPrefix + "_VARMOD_LOW"
                };
                ClearOtherValidComponents(ped, wHash, varmodToClear);

                if (spec.IsMk2WithCamo)
                {
                    int cSlot = mk2Idx % 10;
                    string camoSuffix = (cSlot == 0) ? "_CAMO" : ("_CAMO_" + (cSlot + 1).ToString("D2"));
                    string camoCompName = "COMPONENT_" + spec.CompPrefix + camoSuffix;
                    int camoHash = Function.Call<int>(Hash.GET_HASH_KEY, camoCompName);
                    if (Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, wHash, camoHash))
                    {
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, ped, wHash, camoHash);
                        int camoTint = (mk2Idx * 5 + 3) % 31;
                        Function.Call(Hash.SET_PED_WEAPON_COMPONENT_TINT_INDEX, ped, wHash, camoHash, camoTint);
                    }
                    string slideCamoName = "COMPONENT_" + spec.CompPrefix + "_CAMO" + ((cSlot == 0) ? "_SLIDE" : ("_" + (cSlot + 1).ToString("D2") + "_SLIDE"));
                    int slideHash = Function.Call<int>(Hash.GET_HASH_KEY, slideCamoName);
                    if (Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, wHash, slideHash))
                    {
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, ped, wHash, slideHash);
                        Function.Call(Hash.SET_PED_WEAPON_COMPONENT_TINT_INDEX, ped, wHash, slideHash, (mk2Idx * 5 + 3) % 31);
                    }

                    int baseTint = Mk2VariedBaseTints[mk2Idx % Mk2VariedBaseTints.Length];
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, ped, wHash, baseTint);
                    mk2Idx++;
                }
                else if (spec.IsCustomModelNoVarmod)
                {
                    int tint = CustomModelVariedTints[custIdx % CustomModelVariedTints.Length];
                    Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, ped, wHash, tint);
                    custIdx++;
                }
                else
                {
                    int camo1 = Function.Call<int>(Hash.GET_HASH_KEY, "COMPONENT_" + spec.CompPrefix + "_CAMO1");
                    if (Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, wHash, camo1))
                        Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, ped, wHash, camo1);

                    int tintCount = Function.Call<int>(Hash.GET_WEAPON_TINT_COUNT, wHash);
                    int desiredTint = VanillaVariedTints[vanIdx % VanillaVariedTints.Length];
                    if (tintCount > 1)
                    {
                        Function.Call(Hash.SET_PED_WEAPON_TINT_INDEX, ped, wHash, desiredTint % tintCount);
                    }
                    vanIdx++;
                }

                int maxClip = Function.Call<int>(Hash.GET_MAX_AMMO_IN_CLIP, ped, wHash, true);
                if (maxClip > 0)
                    Function.Call(Hash.SET_AMMO_IN_CLIP, ped, wHash, maxClip);
            }

            if (savedHeldWeap != 0 && Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, ped, savedHeldWeap, false))
            {
                Function.Call(Hash.SET_CURRENT_PED_WEAPON, ped, savedHeldWeap, true);
            }

            VrInputFix.ShowHudNotification("~g~Арсенал VR готов:~s~ на всё оружие установлены макс. обвесы, прицелы и разные скины!");
        }

        private static void ClearOtherValidComponents(int ped, int wHash, string[] candidates)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                int cHash = Function.Call<int>(Hash.GET_HASH_KEY, candidates[i]);
                if (cHash != 0 && Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON_COMPONENT, ped, wHash, cHash))
                {
                    Function.Call(Hash.REMOVE_WEAPON_COMPONENT_FROM_PED, ped, wHash, cHash);
                }
            }
        }

        private static bool TryEquipFirstValid(int ped, int wHash, string[] candidates)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                int cHash = Function.Call<int>(Hash.GET_HASH_KEY, candidates[i]);
                if (cHash != 0 && Function.Call<bool>(Hash.DOES_WEAPON_TAKE_WEAPON_COMPONENT, wHash, cHash))
                {
                    Function.Call(Hash.GIVE_WEAPON_COMPONENT_TO_PED, ped, wHash, cHash);
                    return true;
                }
            }
            return false;
        }
    }
}
