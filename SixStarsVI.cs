// SixStarsVI (VR Edition v3 - Zero-Lag 120Hz, Automatic Corpse & Wreck Sweeper, Instant 0-Star Ceasefire)
// Uses 100% pure Rockstar natives (ZERO SHVDN.NativeMemory pool scans!)
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GTA;
using GTA.Math;
using GTA.Native;

namespace SixStarsVIMod
{
    public class SixStarsVI : Script
    {
        private const int DelayToSixMs   = 5000;  // 5s at 5 stars (~2.5s while shooting) -> 6 Stars
        private const int DelayToSevenMs = 17000; // 17s at 5 stars (~8s while shooting)  -> 7 Stars
        private const int MaxGroundUnits = 2;     // Tuned for butter-smooth 120Hz VR alongside native dispatch.meta!
        private const int MaxAirUnits    = 1;
        private const int SpawnIntervalMs = 10000;
        private const int CorpseTtlMs     = 2500; // Dead soldiers, cops & wrecks vanish after 2.5s!

        private int _fiveStarSince = -1;
        private int _activeTier = 0; // 0 = <6 stars, 6 = 6 stars, 7 = 7 stars
        private int _prevWanted = 0;
        private int _ceasefireUntilMs = 0;
        private int _ceasefireStartedMs = 0;
        private int _nextSpawnTime = 0;
        private int _nextLogicSweepTime = 0;
        private int _relGroupHash = 0;

        private readonly int _hMarine01;
        private readonly int _hMarine02;
        private readonly int _hMarine03;
        private readonly int _hBlackOps01;
        private readonly int _hBlackOps02;
        private readonly int _hPilot01;
        private readonly int _hCopGroup;
        private readonly int _hArmyGroup;
        private readonly int _hWeapRifle;
        private readonly int _hWeapRpg;
        private readonly int[] _hMilVehicles;
        private readonly string[] _ground6 = new string[] { "rhino", "apc", "crusader", "barracks" };
        private readonly string[] _ground7 = new string[] { "khanjali", "rhino", "apc", "insurgent" };

        private readonly Random _rng = new Random();
        private readonly List<int> _vehicles = new List<int>();
        private readonly List<int> _peds = new List<int>();
        private readonly Dictionary<int, int> _deadStamp = new Dictionary<int, int>();
        private IntPtr _nearbyBuf;

        public SixStarsVI()
        {
            _nearbyBuf  = Marshal.AllocHGlobal(8 * 40); // 64-bit RAGE script array: [0]=maxCount(32), [1..32]=handles
            _hMarine01  = Function.Call<int>(Hash.GET_HASH_KEY, "s_m_y_marine_01");
            _hMarine02  = Function.Call<int>(Hash.GET_HASH_KEY, "s_m_y_marine_02");
            _hMarine03  = Function.Call<int>(Hash.GET_HASH_KEY, "s_m_y_marine_03");
            _hBlackOps01 = Function.Call<int>(Hash.GET_HASH_KEY, "s_m_y_blackops_01");
            _hBlackOps02 = Function.Call<int>(Hash.GET_HASH_KEY, "s_m_y_blackops_02");
            _hPilot01   = Function.Call<int>(Hash.GET_HASH_KEY, "s_m_y_pilot_01");
            _hCopGroup  = Function.Call<int>(Hash.GET_HASH_KEY, "COP");
            _hArmyGroup = Function.Call<int>(Hash.GET_HASH_KEY, "ARMY");
            _hWeapRifle = Function.Call<int>(Hash.GET_HASH_KEY, "WEAPON_CARBINERIFLE_MK2");
            _hWeapRpg   = Function.Call<int>(Hash.GET_HASH_KEY, "WEAPON_RPG");
            _hMilVehicles = new int[]
            {
                Function.Call<int>(Hash.GET_HASH_KEY, "rhino"),
                Function.Call<int>(Hash.GET_HASH_KEY, "khanjali"),
                Function.Call<int>(Hash.GET_HASH_KEY, "apc"),
                Function.Call<int>(Hash.GET_HASH_KEY, "insurgent"),
                Function.Call<int>(Hash.GET_HASH_KEY, "crusader"),
                Function.Call<int>(Hash.GET_HASH_KEY, "barracks"),
                Function.Call<int>(Hash.GET_HASH_KEY, "mesa3"),
                Function.Call<int>(Hash.GET_HASH_KEY, "hunter"),
                Function.Call<int>(Hash.GET_HASH_KEY, "savage"),
                Function.Call<int>(Hash.GET_HASH_KEY, "lazer")
            };

            Tick += OnTick;
            Aborted += OnAborted;
        }

        private void OnAborted(object sender, EventArgs e)
        {
            Cleanup(true);
            if (_nearbyBuf != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_nearbyBuf);
                _nearbyBuf = IntPtr.Zero;
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                int playerId = Function.Call<int>(Hash.PLAYER_ID);
                int playerPed = Function.Call<int>(Hash.PLAYER_PED_ID);
                if (playerPed == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, playerPed))
                    return;

                int gameTime = Function.Call<int>(Hash.GET_GAME_TIMER);

                if (Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, playerPed, true))
                {
                    if (_prevWanted > 0 || _activeTier > 0 || _fiveStarSince >= 0)
                        ExecuteFullMilitaryStandDown(playerId, playerPed, gameTime, false);
                    _prevWanted = 0;
                    return;
                }

                int wanted = Function.Call<int>(Hash.GET_PLAYER_WANTED_LEVEL, playerId);

                // 1. CEASEFIRE SHIELD: if player set 0 stars in Trainer from >=1 stars, block residual military fire from re-adding stars!
                if (gameTime < _ceasefireUntilMs)
                {
                    // Allow player to intentionally start a new shootout after 2.0s if shooting
                    bool playerIntentionalShot = (gameTime - _ceasefireStartedMs > 2000) && Function.Call<bool>(Hash.IS_PED_SHOOTING, playerPed);
                    if (playerIntentionalShot)
                    {
                        _ceasefireUntilMs = 0;
                    }
                    else
                    {
                        if (wanted > 0)
                        {
                            Function.Call(Hash.CLEAR_PLAYER_WANTED_LEVEL, playerId);
                            wanted = 0;
                        }
                        PacifyMilitaryRelationships(playerPed);
                        if (gameTime >= _nextLogicSweepTime)
                        {
                            _nextLogicSweepTime = gameTime + 400;
                            PurgeNearbyHostileMilitaryAndCorpses(playerPed, gameTime, true);
                        }
                    }
                }

                // 2. Detect drop below 5 stars (especially Trainer setting 0 stars from 5/6/7 stars!)
                if (wanted < 5)
                {
                    if (_prevWanted >= 5 || _activeTier >= 6 || _fiveStarSince >= 0)
                    {
                        ExecuteFullMilitaryStandDown(playerId, playerPed, gameTime, wanted == 0);
                    }
                    else if (wanted == 0 && _prevWanted > 0)
                    {
                        // Even dropping from 1..4 stars to 0 via Trainer: brief ceasefire & corpse sweep
                        _ceasefireStartedMs = gameTime;
                        _ceasefireUntilMs = gameTime + 4000;
                        PacifyMilitaryRelationships(playerPed);
                        PurgeNearbyHostileMilitaryAndCorpses(playerPed, gameTime, true);
                    }
                    else if (wanted > 0 && gameTime >= _nextLogicSweepTime)
                    {
                        // At 1..4 stars: still sweep dead corpses every 800ms so bodies never pile up!
                        _nextLogicSweepTime = gameTime + 800;
                        PurgeNearbyHostileMilitaryAndCorpses(playerPed, gameTime, false);
                    }

                    _prevWanted = wanted;
                    return;
                }

                _prevWanted = wanted;

                // 3. Active 5 -> 6 -> 7 Stars Warzone!
                // Reduce ambient civilian peds/traffic during heavy 5-7 star warzone so 120Hz VR stays 100% lag-free!
                Function.Call(Hash.SET_PED_DENSITY_MULTIPLIER_THIS_FRAME, 0.25f);
                Function.Call(Hash.SET_SCENARIO_PED_DENSITY_MULTIPLIER_THIS_FRAME, 0.20f, 0.20f);
                Function.Call(Hash.SET_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 0.30f);
                Function.Call(Hash.SET_RANDOM_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 0.30f);
                Function.Call(Hash.SET_PARKED_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME, 0.20f);

                if (_fiveStarSince < 0)
                    _fiveStarSince = gameTime;

                if (Function.Call<bool>(Hash.IS_PED_SHOOTING, playerPed))
                    _fiveStarSince -= 180;

                int elapsed = gameTime - _fiveStarSince;
                if (_activeTier < 6 && elapsed >= DelayToSixMs)
                {
                    _activeTier = 6;
                    _nextSpawnTime = gameTime;
                    PostTicker("~r~★★★★★★ 6 ЗВЁЗД РОЗЫСКА~s~ — Армия и танки ~y~Rhino~s~ выдвинулись на перехват!");
                }
                else if (_activeTier == 6 && elapsed >= DelayToSevenMs)
                {
                    _activeTier = 7;
                    _nextSpawnTime = gameTime;
                    PostTicker("~r~★★★★★★★ 7 ЗВЁЗД РОЗЫСКА~s~ — Военное положение! Танки ~r~Khanjali~s~, БТР и ~y~Hunter~s~!");
                }

                Function.Call(Hash.SET_DISPATCH_COPS_FOR_PLAYER, playerId, true);
                DrawVrStarsHud(playerId, playerPed, gameTime);

                // Throttled 600ms heavy logic: corpse & wreck deletion + crew check + unit spawn (ZERO per-frame lag!)
                if (gameTime >= _nextLogicSweepTime)
                {
                    _nextLogicSweepTime = gameTime + 600;
                    PreRequestModelsAsync();
                    PruneTrackedDeadAndFar(playerPed, gameTime);
                    PurgeNearbyHostileMilitaryAndCorpses(playerPed, gameTime, false);
                    CrewClosestDispatchMilitaryVehicle(playerPed);

                    if (_activeTier >= 6 && gameTime >= _nextSpawnTime)
                    {
                        _nextSpawnTime = gameTime + SpawnIntervalMs;
                        RunMilitaryDispatch(playerPed);
                    }
                }
            }
            catch { }
        }

        private void ExecuteFullMilitaryStandDown(int playerId, int playerPed, int gameTime, bool setToZeroStars)
        {
            _fiveStarSince = -1;
            _activeTier = 0;

            // Immediately DELETE all spawned soldiers, tanks, APCs & helis (never leave them shooting!)
            Cleanup(true);
            PacifyMilitaryRelationships(playerPed);

            if (setToZeroStars)
            {
                _ceasefireStartedMs = gameTime;
                _ceasefireUntilMs = gameTime + 6500;
                Vector3 pPos = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, playerPed, true);
                Function.Call(Hash.CLEAR_AREA_OF_COPS, pPos.X, pPos.Y, pPos.Z, 450.0f, 0);
                Function.Call(Hash.CLEAR_PLAYER_WANTED_LEVEL, playerId);
                PurgeNearbyHostileMilitaryAndCorpses(playerPed, gameTime, true);
                PurgeNearbyMilitaryVehicles(playerPed);
            }
        }

        private void PacifyMilitaryRelationships(int playerPed)
        {
            int playerGroup = Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, playerPed);
            if (_relGroupHash != 0)
            {
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _relGroupHash, playerGroup);
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, playerGroup, _relGroupHash);
            }
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _hArmyGroup, playerGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, playerGroup, _hArmyGroup);
        }

        private void EnsureHostileRelationshipGroup(int playerPed)
        {
            if (_relGroupHash == 0)
            {
                OutputArgument outHash = new OutputArgument();
                Function.Call(Hash.ADD_RELATIONSHIP_GROUP, "SIXSTAR_ARMY_VR", outHash);
                _relGroupHash = outHash.GetResult<int>();
            }
            int playerGroup = Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, playerPed);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, _relGroupHash, playerGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, playerGroup, _relGroupHash);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, _hArmyGroup, playerGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, playerGroup, _hArmyGroup);

            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _relGroupHash, _hCopGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _hCopGroup, _relGroupHash);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _relGroupHash, _hArmyGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _hArmyGroup, _relGroupHash);
        }

        private bool IsMilitaryPedModel(int model)
        {
            return model == _hMarine01 || model == _hMarine02 || model == _hMarine03 ||
                   model == _hBlackOps01 || model == _hBlackOps02 || model == _hPilot01;
        }

        // Pure Rockstar native nearby ped scanner:
        // 1) Deletes dead corpses after 2.5s so warzones NEVER lag!
        // 2) When purgeLiveHostileMilitary == true (0 stars set in Trainer!), instantly deletes/pacifies all nearby soldiers!
        private void PurgeNearbyHostileMilitaryAndCorpses(int playerPed, int gameTime, bool purgeLiveHostileMilitary)
        {
            if (_nearbyBuf == IntPtr.Zero) return;
            Marshal.WriteInt64(_nearbyBuf, 0, 32L);
            for (int z = 1; z <= 32; z++) Marshal.WriteInt64(_nearbyBuf, z * 8, 0L);

            int count = Function.Call<int>(Hash.GET_PED_NEARBY_PEDS, playerPed, _nearbyBuf, -1);
            if (count <= 0) return;
            if (count > 32) count = 32;

            for (int i = 0; i < count; i++)
            {
                int ped = unchecked((int)Marshal.ReadInt64(_nearbyBuf, (i + 1) * 8));
                if (ped <= 0 || ped == playerPed) continue;
                if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, ped) ||
                    !Function.Call<bool>(Hash.IS_ENTITY_A_PED, ped) ||
                    Function.Call<bool>(Hash.IS_PED_A_PLAYER, ped))
                    continue;

                bool isDead = Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, ped, true);
                if (isDead)
                {
                    // Never delete story mission characters; delete dead cops/soldiers/ambient corpses after 2.5s!
                    if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, ped) && !_peds.Contains(ped))
                        continue;

                    int firstDead;
                    if (!_deadStamp.TryGetValue(ped, out firstDead))
                    {
                        _deadStamp[ped] = gameTime;
                    }
                    else if (gameTime - firstDead >= CorpseTtlMs)
                    {
                        _deadStamp.Remove(ped);
                        SafeDeletePed(ped);
                    }
                }
                else if (purgeLiveHostileMilitary)
                {
                    int mdl = Function.Call<int>(Hash.GET_ENTITY_MODEL, ped);
                    int rel = Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, ped);
                    bool inCombat = Function.Call<bool>(Hash.IS_PED_IN_COMBAT, ped, playerPed);
                    if (IsMilitaryPedModel(mdl) || rel == _hArmyGroup || (_relGroupHash != 0 && rel == _relGroupHash) ||
                        (inCombat && Function.Call<int>(Hash.GET_PED_TYPE, ped) == 29))
                    {
                        Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, ped);
                        SafeDeletePed(ped);
                    }
                }
            }
        }

        private void PurgeNearbyMilitaryVehicles(int playerPed)
        {
            Vector3 pPos = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, playerPed, true);
            int playerVeh = Function.Call<int>(Hash.GET_VEHICLE_PED_IS_IN, playerPed, true);
            for (int m = 0; m < _hMilVehicles.Length; m++)
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    int veh = Function.Call<int>(Hash.GET_CLOSEST_VEHICLE, pPos.X, pPos.Y, pPos.Z, 380.0f, _hMilVehicles[m], 70);
                    if (veh == 0 || veh == playerVeh || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, veh))
                        break;
                    for (int seat = -1; seat <= 2; seat++)
                    {
                        int occ = Function.Call<int>(Hash.GET_PED_IN_VEHICLE_SEAT, veh, seat, false);
                        if (occ != 0 && occ != playerPed && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, occ))
                            SafeDeletePed(occ);
                    }
                    SafeDeleteVehicle(veh);
                }
            }
        }

        private void PreRequestModelsAsync()
        {
            Function.Call(Hash.REQUEST_MODEL, _hMarine03);
            Function.Call(Hash.REQUEST_MODEL, _hMarine01);
            Function.Call(Hash.REQUEST_MODEL, _hPilot01);
            string[] gList = (_activeTier >= 7) ? _ground7 : _ground6;
            for (int i = 0; i < gList.Length; i++)
                Function.Call(Hash.REQUEST_MODEL, Function.Call<int>(Hash.GET_HASH_KEY, gList[i]));
            Function.Call(Hash.REQUEST_MODEL, Function.Call<int>(Hash.GET_HASH_KEY, _activeTier >= 7 ? "hunter" : "savage"));
        }

        private void RunMilitaryDispatch(int playerPed)
        {
            EnsureHostileRelationshipGroup(playerPed);

            int groundCount = 0, airCount = 0;
            for (int i = 0; i < _vehicles.Count; i++)
            {
                int v = _vehicles[i];
                if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, v)) continue;
                int m = Function.Call<int>(Hash.GET_ENTITY_MODEL, v);
                if (Function.Call<bool>(Hash.IS_THIS_MODEL_A_HELI, m)) airCount++;
                else groundCount++;
            }

            Vector3 pPos = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, playerPed, true);

            if (airCount < MaxAirUnits && (_activeTier >= 7 || _rng.Next(2) == 0))
            {
                string heliName = (_activeTier >= 7 && _rng.Next(2) == 0) ? "hunter" : "savage";
                SpawnCrewedHeliAsyncReady(heliName, pPos, playerPed);
            }

            if (groundCount < MaxGroundUnits)
            {
                string vehName;
                int roll = _rng.Next(100);
                if (_activeTier >= 7)
                {
                    if (roll < 42)      vehName = "khanjali";
                    else if (roll < 72) vehName = "rhino";
                    else if (roll < 88) vehName = "apc";
                    else                vehName = "insurgent";
                }
                else
                {
                    if (roll < 45)      vehName = "rhino";
                    else if (roll < 75) vehName = "apc";
                    else if (roll < 90) vehName = "crusader";
                    else                vehName = "barracks";
                }
                SpawnCrewedGroundUnitAsyncReady(vehName, pPos, playerPed);
            }
        }

        private void SpawnCrewedGroundUnitAsyncReady(string vehModelName, Vector3 playerPos, int playerPed)
        {
            int vHash = Function.Call<int>(Hash.GET_HASH_KEY, vehModelName);
            Function.Call(Hash.REQUEST_MODEL, vHash);
            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, vHash) ||
                !Function.Call<bool>(Hash.HAS_MODEL_LOADED, _hMarine03) ||
                !Function.Call<bool>(Hash.HAS_MODEL_LOADED, _hMarine01))
                return;

            Vector3 spawnPos = Vector3.Zero;
            float heading = 0f;
            bool foundNode = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                double ang = _rng.NextDouble() * Math.PI * 2.0;
                float dist = 72.0f + (float)(_rng.NextDouble() * 50.0);
                Vector3 probe = new Vector3(
                    playerPos.X + (float)Math.Cos(ang) * dist,
                    playerPos.Y + (float)Math.Sin(ang) * dist,
                    playerPos.Z);

                OutputArgument outPos = new OutputArgument();
                OutputArgument outHeading = new OutputArgument();
                OutputArgument unusedArg = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_NTH_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                    probe.X, probe.Y, probe.Z, 1, outPos, outHeading, unusedArg, 1, 3.0f, 0.0f))
                {
                    Vector3 np = outPos.GetResult<Vector3>();
                    float d = np.DistanceTo(playerPos);
                    if (d >= 42.0f && d <= 165.0f)
                    {
                        spawnPos = np;
                        heading = (float)(Math.Atan2(playerPos.Y - np.Y, playerPos.X - np.X) * (180.0 / Math.PI)) - 90.0f;
                        foundNode = true;
                        break;
                    }
                }
            }
            if (!foundNode) return;

            int veh = Function.Call<int>(Hash.CREATE_VEHICLE, vHash, spawnPos.X, spawnPos.Y, spawnPos.Z + 0.5f, heading, false, false, false);
            if (veh == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, veh))
                return;

            Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, veh, 5.0f);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, veh, true, true, false);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, veh, 4);

            bool isTank = (vehModelName == "rhino" || vehModelName == "khanjali" || vehModelName == "apc");
            int driver = Function.Call<int>(Hash.CREATE_PED_INSIDE_VEHICLE, veh, 29, _hMarine03, -1, false, true);
            if (driver == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, driver))
            {
                SafeDeleteVehicle(veh);
                return;
            }

            ConfigureSoldier(driver, isTank, true);
            Function.Call(Hash.SET_DRIVER_ABILITY, driver, 1.0f);
            Function.Call(Hash.SET_DRIVER_AGGRESSIVENESS, driver, 1.0f);
            if (isTank)
                Function.Call(Hash.TASK_COMBAT_PED, driver, playerPed, 0, 16);
            else
                Function.Call(Hash.TASK_VEHICLE_CHASE, driver, playerPed);

            if (vehModelName != "rhino" && Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, veh, 0, false))
            {
                int pass = Function.Call<int>(Hash.CREATE_PED_INSIDE_VEHICLE, veh, 29, _hMarine01, 0, false, true);
                if (pass != 0 && Function.Call<bool>(Hash.DOES_ENTITY_EXIST, pass))
                {
                    ConfigureSoldier(pass, isTank, false);
                    Function.Call(Hash.TASK_COMBAT_PED, pass, playerPed, 0, 16);
                }
            }

            AttachMilitaryBlip(veh, (vehModelName == "rhino" || vehModelName == "khanjali") ? 421 : 426);
            _vehicles.Add(veh);
            Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, vHash);
        }

        private void SpawnCrewedHeliAsyncReady(string heliModelName, Vector3 playerPos, int playerPed)
        {
            int vHash = Function.Call<int>(Hash.GET_HASH_KEY, heliModelName);
            Function.Call(Hash.REQUEST_MODEL, vHash);
            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, vHash) ||
                !Function.Call<bool>(Hash.HAS_MODEL_LOADED, _hPilot01))
                return;

            double ang = _rng.NextDouble() * Math.PI * 2.0;
            Vector3 sPos = new Vector3(
                playerPos.X + (float)Math.Cos(ang) * 150.0f,
                playerPos.Y + (float)Math.Sin(ang) * 150.0f,
                playerPos.Z + 72.0f);

            int heli = Function.Call<int>(Hash.CREATE_VEHICLE, vHash, sPos.X, sPos.Y, sPos.Z, 0.0f, false, false, false);
            if (heli == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, heli))
                return;

            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, heli, true, true, false);
            Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, heli);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, heli, 4);

            int pilot = Function.Call<int>(Hash.CREATE_PED_INSIDE_VEHICLE, heli, 29, _hPilot01, -1, false, true);
            if (pilot == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, pilot))
            {
                SafeDeleteVehicle(heli);
                return;
            }

            ConfigureSoldier(pilot, true, true);
            if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, heli, 0, false))
            {
                int coPilot = Function.Call<int>(Hash.CREATE_PED_INSIDE_VEHICLE, heli, 29, _hPilot01, 0, false, true);
                if (coPilot != 0)
                {
                    ConfigureSoldier(coPilot, true, false);
                    Function.Call(Hash.TASK_COMBAT_PED, coPilot, playerPed, 0, 16);
                }
            }

            Function.Call(Hash.TASK_COMBAT_PED, pilot, playerPed, 0, 16);
            AttachMilitaryBlip(heli, 422);
            _vehicles.Add(heli);
            Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, vHash);
        }

        private void CrewClosestDispatchMilitaryVehicle(int playerPed)
        {
            if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, _hMarine03))
                return;

            Vector3 pPos = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, playerPed, true);
            int playerVeh = Function.Call<int>(Hash.GET_VEHICLE_PED_IS_IN, playerPed, true);

            for (int i = 0; i < 6; i++) // rhino, khanjali, apc, insurgent, crusader, barracks
            {
                int veh = Function.Call<int>(Hash.GET_CLOSEST_VEHICLE, pPos.X, pPos.Y, pPos.Z, 150.0f, _hMilVehicles[i], 70);
                if (veh == 0 || veh == playerVeh || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, veh))
                    continue;

                if (Function.Call<bool>(Hash.IS_ENTITY_DEAD, veh, false) ||
                    Function.Call<float>(Hash.GET_VEHICLE_ENGINE_HEALTH, veh) <= 0.0f)
                {
                    // Clean up wrecked native dispatch tanks/trucks > 22m away so streets don't clog & lag!
                    if (Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, veh, true).DistanceTo(pPos) > 22.0f)
                        SafeDeleteVehicle(veh);
                    continue;
                }

                if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, veh, -1, false))
                {
                    if (Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, veh, true).DistanceTo(pPos) >= 18.0f)
                    {
                        EnsureHostileRelationshipGroup(playerPed);
                        Function.Call(Hash.SET_VEHICLE_ENGINE_ON, veh, true, true, false);
                        Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, veh, 4);
                        int drv = Function.Call<int>(Hash.CREATE_PED_INSIDE_VEHICLE, veh, 29, _hMarine03, -1, false, true);
                        if (drv != 0)
                        {
                            ConfigureSoldier(drv, i <= 2, true);
                            Function.Call(Hash.TASK_COMBAT_PED, drv, playerPed, 0, 16);
                        }
                    }
                }
            }
        }

        private void PruneTrackedDeadAndFar(int playerPed, int gameTime)
        {
            Vector3 pPos = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, playerPed, true);

            for (int i = _vehicles.Count - 1; i >= 0; i--)
            {
                int v = _vehicles[i];
                if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, v))
                {
                    _deadStamp.Remove(v);
                    _vehicles.RemoveAt(i);
                    continue;
                }
                bool dead = Function.Call<bool>(Hash.IS_ENTITY_DEAD, v, false) ||
                            Function.Call<float>(Hash.GET_VEHICLE_ENGINE_HEALTH, v) <= 0.0f;
                float dist = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, v, true).DistanceTo(pPos);
                if (dist > 260.0f)
                {
                    _deadStamp.Remove(v);
                    SafeDeleteVehicle(v);
                    _vehicles.RemoveAt(i);
                }
                else if (dead)
                {
                    ReleaseBlip(v);
                    int firstDead;
                    if (!_deadStamp.TryGetValue(v, out firstDead))
                        _deadStamp[v] = gameTime;
                    else if (gameTime - firstDead >= 4500)
                    {
                        _deadStamp.Remove(v);
                        SafeDeleteVehicle(v);
                        _vehicles.RemoveAt(i);
                    }
                }
            }

            for (int i = _peds.Count - 1; i >= 0; i--)
            {
                int p = _peds[i];
                if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, p))
                {
                    _deadStamp.Remove(p);
                    _peds.RemoveAt(i);
                    continue;
                }
                bool dead = Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, p, true);
                float dist = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, p, true).DistanceTo(pPos);
                if (dist > 260.0f)
                {
                    _deadStamp.Remove(p);
                    SafeDeletePed(p);
                    _peds.RemoveAt(i);
                }
                else if (dead)
                {
                    ReleaseBlip(p);
                    int firstDead;
                    if (!_deadStamp.TryGetValue(p, out firstDead))
                        _deadStamp[p] = gameTime;
                    else if (gameTime - firstDead >= CorpseTtlMs)
                    {
                        _deadStamp.Remove(p);
                        SafeDeletePed(p);
                        _peds.RemoveAt(i);
                    }
                }
            }
        }

        private void DrawVrStarsHud(int playerId, int playerPed, int gameTime)
        {
            if (Function.Call<bool>(Hash.IS_PAUSE_MENU_ACTIVE) || Function.Call<bool>(Hash.IS_HUD_HIDDEN))
                return;

            Function.Call(Hash.REQUEST_STREAMED_TEXTURE_DICT, "mpleaderboard", false);
            if (!Function.Call<bool>(Hash.HAS_STREAMED_TEXTURE_DICT_LOADED, "mpleaderboard"))
                return;

            bool grayed = Function.Call<bool>(Hash.ARE_PLAYER_FLASHING_STARS_ABOUT_TO_DROP, playerId) ||
                          Function.Call<bool>(Hash.ARE_PLAYER_STARS_GREYED_OUT, playerId);
            bool flashPhase = ((gameTime / 320) % 2) == 0;
            int totalSlots = (_activeTier >= 7) ? 7 : 6;

            Function.Call(Hash.SET_SCRIPT_GFX_DRAW_BEHIND_PAUSEMENU, false);
            float baseRightX = 0.905f;
            float topY = 0.058f;
            float stepX = 0.0205f;
            float starW = 0.0175f;
            float starH = 0.0300f;

            float barW = totalSlots * stepX + 0.014f;
            float barCenterX = baseRightX - ((totalSlots - 1) * stepX * 0.5f);
            Function.Call(Hash.DRAW_RECT, barCenterX, topY, barW, 0.038f, 0, 0, 0, 145);

            for (int i = 0; i < totalSlots; i++)
            {
                int starNum = i + 1;
                bool earned = (starNum <= 5) || (starNum <= _activeTier);
                int r, g, b, a;
                if (!earned) { r = 95; g = 95; b = 95; a = 155; }
                else if (grayed) { r = 155; g = 155; b = 155; a = 210; }
                else if (starNum >= 6)
                {
                    if (flashPhase) { r = 255; g = 215; b = 55; a = 255; }
                    else            { r = 255; g = 60;  b = 55; a = 255; }
                }
                else { r = 255; g = 255; b = 255; a = 245; }

                Function.Call(Hash.DRAW_SPRITE, "mpleaderboard", "leaderboard_star_icon", baseRightX - (i * stepX), topY, starW, starH, 0.0f, r, g, b, a);
            }

            if (_activeTier >= 6)
            {
                int wristBone = Function.Call<int>(Hash.GET_PED_BONE_INDEX, playerPed, 18905);
                if (wristBone >= 0)
                {
                    Vector3 wPos = Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, playerPed, wristBone);
                    if (wPos != Vector3.Zero)
                    {
                        Function.Call(Hash.SET_DRAW_ORIGIN, wPos.X, wPos.Y, wPos.Z + 0.11f, 0);
                        float wStep = 0.014f;
                        float wStart = ((totalSlots - 1) * wStep) * 0.5f;
                        Function.Call(Hash.DRAW_RECT, 0.0f, 0.0f, totalSlots * wStep + 0.010f, 0.026f, 0, 0, 0, 155);
                        for (int i = 0; i < totalSlots; i++)
                        {
                            int starNum = i + 1;
                            int sr = 255;
                            int sg = (starNum >= 6) ? (flashPhase ? 215 : 65) : 255;
                            int sb = (starNum >= 6) ? 55 : 255;
                            if (grayed) { sr = 150; sg = 150; sb = 150; }
                            Function.Call(Hash.DRAW_SPRITE, "mpleaderboard", "leaderboard_star_icon", wStart - i * wStep, 0.0f, 0.0125f, 0.0215f, 0.0f, sr, sg, sb, 245);
                        }
                        Function.Call(Hash.CLEAR_DRAW_ORIGIN);
                    }
                }
            }
        }

        private static void AttachMilitaryBlip(int veh, int sprite)
        {
            int blip = Function.Call<int>(Hash.ADD_BLIP_FOR_ENTITY, veh);
            if (blip != 0)
            {
                Function.Call(Hash.SET_BLIP_SPRITE, blip, sprite);
                Function.Call(Hash.SET_BLIP_COLOUR, blip, 1);
                Function.Call(Hash.SET_BLIP_SCALE, blip, 0.85f);
            }
        }

        private void ConfigureSoldier(int ped, bool stayInVehicle, bool isDriver)
        {
            Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, ped, _relGroupHash);
            Function.Call(Hash.SET_PED_ARMOUR, ped, 100);
            Function.Call(Hash.SET_PED_ACCURACY, ped, _activeTier >= 7 ? 50 : 38);
            Function.Call(Hash.SET_PED_COMBAT_ABILITY, ped, 2);
            Function.Call(Hash.SET_PED_COMBAT_MOVEMENT, ped, 2);
            Function.Call(Hash.SET_PED_COMBAT_RANGE, ped, 2);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 46, true);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 5, true);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 1, true);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 2, true);

            if (stayInVehicle)
            {
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 3, false);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 52, true);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 53, true);
            }

            int weap = (!stayInVehicle && !isDriver && _activeTier >= 7 && _rng.Next(5) == 0) ? _hWeapRpg : _hWeapRifle;
            Function.Call(Hash.GIVE_WEAPON_TO_PED, ped, weap, 999, false, true);
            Function.Call(Hash.SET_PED_KEEP_TASK, ped, true);
            _peds.Add(ped);
        }

        private static void ReleaseBlip(int handle)
        {
            int b = Function.Call<int>(Hash.GET_BLIP_FROM_ENTITY, handle);
            if (b != 0 && Function.Call<bool>(Hash.DOES_BLIP_EXIST, b))
            {
                OutputArgument bArg = new OutputArgument(b);
                Function.Call(Hash.REMOVE_BLIP, bArg);
            }
        }

        private static void SafeDeleteVehicle(int handle)
        {
            if (handle == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, handle)) return;
            ReleaseBlip(handle);
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, handle, true, true);
            OutputArgument arg = new OutputArgument(handle);
            Function.Call(Hash.DELETE_VEHICLE, arg);
        }

        private static void SafeDeletePed(int handle)
        {
            if (handle == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, handle)) return;
            ReleaseBlip(handle);
            Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, handle, true, true);
            OutputArgument arg = new OutputArgument(handle);
            Function.Call(Hash.DELETE_PED, arg);
        }

        private void Cleanup(bool deleteImmediate)
        {
            for (int i = _peds.Count - 1; i >= 0; i--)
            {
                if (deleteImmediate) SafeDeletePed(_peds[i]);
            }
            for (int i = _vehicles.Count - 1; i >= 0; i--)
            {
                if (deleteImmediate) SafeDeleteVehicle(_vehicles[i]);
            }
            _peds.Clear();
            _vehicles.Clear();
            _deadStamp.Clear();
        }

        private static void PostTicker(string msg)
        {
            Function.Call(Hash.BEGIN_TEXT_COMMAND_THEFEED_POST, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, msg);
            Function.Call(Hash.END_TEXT_COMMAND_THEFEED_POST_TICKER, false, true);
        }
    }
}
