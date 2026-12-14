using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Microsoft.FlightSimulator.SimConnect;

namespace FsxCoPilotBridge
{
    public class SimConnectClient : IDisposable
    {
        private class FlightCheckpoint
        {
            public SimPositionData Pos;
            public SimVelocityData Vel;
            public SimPowerData Power;
            public int LNav, LBeacon, LLand, LTaxi, LStrobe, LPanel, LCabin;
            public int Battery, Avionics;
        }

        private enum DEFINITIONS { Position, Velocity, Yoke, Power, Status, EngineSystems, Avionics }
        private enum REQUESTS { Position, Velocity, Yoke, Power, Status, EngineSystems, Avionics }
        private enum GROUPS { FlightControlMask }
        private enum PRIORITY : uint { HIGHEST = 1 }

        private enum EVENTS
        {
            TextNotice,
            FreezeLatLon, FreezeAlt, FreezeAtt,

            AxisElevatorSet, ElevatorSet, ElevUp, ElevDown, ElevTrimUp, ElevTrimDn, AxisElevTrimSet,
            AxisAileronsSet, AileronSet, AileronsLeft, AileronsRight,
            AxisRudderSet, RudderSet, RudderLeft, RudderRight, RudderCenter,
            AxisThrottleSet, AxisThrottle1Set, AxisThrottle2Set, AxisThrottle3Set, AxisThrottle4Set,
            ThrottleSet, Throttle1Set, Throttle2Set, Throttle3Set, Throttle4Set,
            ThrottleIncr, ThrottleDecr, ThrottleIncrSmall, ThrottleDecrSmall, ThrottleFull, ThrottleCut,
            AxisPropellerSet, AxisPropeller1Set, AxisPropeller2Set, PropPitchSet, PropPitchIncr, PropPitchDecr,
            AxisMixtureSet, AxisMixture1Set, AxisMixture2Set, MixtureSet, MixtureIncr, MixtureDecr, MixtureRich, MixtureLean,

            GearSet, FlapsIncr, FlapsDecr,
            SpoilersSet, SpoilersArmToggle,
            ParkingBrakes, IncreaseAutobrake, DecreaseAutobrake,

            ToggleNavLights, ToggleBeaconLights, LandingLightsSet,
            ToggleTaxiLights, StrobesSet, PanelLightsToggle,
            ToggleRecogLights, ToggleWingLights, ToggleLogoLights, ToggleCabinLights,

            ToggleMasterBattery, ToggleAvionicsMaster,
            ToggleAlternator1, ToggleAlternator2,
            PitotHeatToggle, ToggleStructuralDeice, TogglePropellerDeice,
            KohlsmanSet, Barometric, ZuluHoursSet, ZuluMinutesSet,

            ToggleFuelPump1, ToggleFuelPump2,
            ToggleFuelValve1, ToggleFuelValve2,
            FuelSel1Set, FuelSel2Set,
            Mag1Off, Mag1Right, Mag1Left, Mag1Both,
            Mag2Off, Mag2Right, Mag2Left, Mag2Both,
            ToggleStarter1, ToggleStarter2,
            CowlFlap1Set, CowlFlap2Set,

            ApMaster, ToggleFlightDirector, AutoThrottleArm,
            ApHdgHold, HeadingBugSet,
            ApAltHold, ApAltVarSetEnglish,
            ApVsHold, ApVsVarSetEnglish,
            ApAirspeedHold, ApSpdVarSet,
            ApMachHold, ApMachVarSet,
            ApNav1Hold, ApAprHold, YawDamperToggle, ApWingLeveler,

            Com1Set, Com1StbySet, Com1Swap,
            Com2Set, Com2StbySet, Com2Swap,
            Nav1Set, Nav1StbySet, Nav1Swap,
            Nav2Set, Nav2StbySet, Nav2Swap,
            Vor1Set, Vor2Set, XpdrSet
        }

        private static readonly EVENTS[] MaskedFlightEvents =
        {
            EVENTS.AxisElevatorSet, EVENTS.ElevatorSet, EVENTS.ElevUp, EVENTS.ElevDown,
            EVENTS.ElevTrimUp, EVENTS.ElevTrimDn, EVENTS.AxisElevTrimSet,
            EVENTS.AxisAileronsSet, EVENTS.AileronSet, EVENTS.AileronsLeft, EVENTS.AileronsRight,
            EVENTS.AxisRudderSet, EVENTS.RudderSet, EVENTS.RudderLeft, EVENTS.RudderRight, EVENTS.RudderCenter,
            EVENTS.AxisThrottleSet, EVENTS.AxisThrottle1Set, EVENTS.AxisThrottle2Set, EVENTS.AxisThrottle3Set, EVENTS.AxisThrottle4Set,
            EVENTS.ThrottleSet, EVENTS.Throttle1Set, EVENTS.Throttle2Set, EVENTS.Throttle3Set, EVENTS.Throttle4Set,
            EVENTS.ThrottleIncr, EVENTS.ThrottleDecr, EVENTS.ThrottleIncrSmall, EVENTS.ThrottleDecrSmall, EVENTS.ThrottleFull, EVENTS.ThrottleCut,
            EVENTS.AxisPropellerSet, EVENTS.AxisPropeller1Set, EVENTS.AxisPropeller2Set, EVENTS.PropPitchSet, EVENTS.PropPitchIncr, EVENTS.PropPitchDecr,
            EVENTS.AxisMixtureSet, EVENTS.AxisMixture1Set, EVENTS.AxisMixture2Set, EVENTS.MixtureSet, EVENTS.MixtureIncr, EVENTS.MixtureDecr, EVENTS.MixtureRich, EVENTS.MixtureLean
        };

        private static readonly Dictionary<string, EVENTS> DirectCommandMap = new Dictionary<string, EVENTS>(StringComparer.OrdinalIgnoreCase)
        {
            ["FLAPS_INCR"] = EVENTS.FlapsIncr,
            ["FLAPS_DECR"] = EVENTS.FlapsDecr,
            ["INCREASE_AUTOBRAKE_CONTROL"] = EVENTS.IncreaseAutobrake,
            ["DECREASE_AUTOBRAKE_CONTROL"] = EVENTS.DecreaseAutobrake,
            ["COM_STBY_RADIO_SWAP"] = EVENTS.Com1Swap,
            ["COM2_RADIO_SWAP"] = EVENTS.Com2Swap,
            ["NAV1_RADIO_SWAP"] = EVENTS.Nav1Swap,
            ["NAV2_RADIO_SWAP"] = EVENTS.Nav2Swap,
            ["BAROMETRIC"] = EVENTS.Barometric,
            ["ZULU_HOURS_SET"] = EVENTS.ZuluHoursSet,
            ["ZULU_MINUTES_SET"] = EVENTS.ZuluMinutesSet
        };

        private SimConnect _sim;
        private readonly AutoResetEvent _waitHandle = new AutoResetEvent(false);
        private readonly ConcurrentQueue<Action> _actions = new ConcurrentQueue<Action>();
        private readonly Random _rng = new Random();

        private Dictionary<string, int> _localCockpit;
        private readonly Dictionary<string, long> _ignoreLocalDiffUntil = new Dictionary<string, long>();
        private readonly Dictionary<string, int> _pendingOutbound = new Dictionary<string, int>();
        private long _lastOutboundFlushMs;

        // Mod Menu v2: Checkpoint + Loops + JATO + SNAP
        private FlightCheckpoint _checkpoint;
        private volatile bool _chaosAfterburner;
        private volatile bool _chaosZeroG;
        private volatile bool _chaosLunarG;
        private volatile bool _chaosTurbulence;
        private volatile bool _chaosDisco;
        private long _jatoUntilMs;
        private long _lastChaosTickMs;
        private long _lastDiscoTickMs;
        private volatile bool _snapNextTelemetry;

        private Thread _pumpThread;
        private volatile bool _running;
        private volatile bool _connected;
        private bool _isFrozen;

        private SimPositionData _lastPos;
        private SimVelocityData _lastVel;
        private SimYokeData _lastYoke;
        private SimPowerData _lastPower;
        private SimStatusData _lastStatus;
        private SimEngineSystemsData _lastEng;
        private SimAvionicsData _lastAvionics;
        private bool _hasPos, _hasVel, _hasYoke, _hasPower, _hasStatus, _hasEng, _hasAvionics;

        public bool IsConnected => _connected;
        public string CurrentAircraftTitle => _hasStatus ? (_lastStatus.Title ?? string.Empty).Trim() : string.Empty;

        public event Action<FlightTelemetry, bool> OnTelemetrySample;
        public event Action<List<SysChange>, bool> OnLocalCockpitChanges;
        public event Action OnConnected;
        public event Action OnDisconnected;

        public bool TryConnect()
        {
            if (_connected) return true;
            try
            {
                _sim = new SimConnect("FSX CoPilot Bridge v4", IntPtr.Zero, 0, _waitHandle, 0);
                _sim.OnRecvOpen += (_, __) =>
                {
                    Console.WriteLine("[SimConnect] Conectado ao FSX: Steam Edition (Fase 4 / v4.0).");
                    ShowSimText("[FSX CoPilot v4] Conectado! Pressione F9 para HUD.", "green", 4.0f);
                    OnConnected?.Invoke();
                };
                _sim.OnRecvQuit += (_, __) => HandleDisconnect();
                _sim.OnRecvException += (_, ex) =>
                    Console.WriteLine($"[SimConnect Excecao] {(SIMCONNECT_EXCEPTION)ex.dwException}");
                _sim.OnRecvSimobjectData += OnRecvData;

                RegisterDefinitions();
                MapEvents();

                _sim.RequestDataOnSimObject(REQUESTS.Position, DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.VISUAL_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);
                _sim.RequestDataOnSimObject(REQUESTS.Velocity, DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.VISUAL_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);
                _sim.RequestDataOnSimObject(REQUESTS.Yoke, DEFINITIONS.Yoke, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.VISUAL_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);
                _sim.RequestDataOnSimObject(REQUESTS.Power, DEFINITIONS.Power, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.VISUAL_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);
                _sim.RequestDataOnSimObject(REQUESTS.Status, DEFINITIONS.Status, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.SIM_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 2, 0);
                _sim.RequestDataOnSimObject(REQUESTS.EngineSystems, DEFINITIONS.EngineSystems, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.SIM_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 2, 0);
                _sim.RequestDataOnSimObject(REQUESTS.Avionics, DEFINITIONS.Avionics, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD.SIM_FRAME, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 2, 0);

                _localCockpit = null;
                _connected = true;
                _running = true;
                _pumpThread = new Thread(PumpLoop) { IsBackground = true };
                _pumpThread.Start();
                return true;
            }
            catch
            {
                CleanupSim();
                return false;
            }
        }

        private static string ToAsciiSafe(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text)
            {
                if (ch >= 32 && ch <= 126) sb.Append(ch);
                else if ("áàãâä".IndexOf(ch) >= 0) sb.Append('a');
                else if ("ÁÀÃÂÄ".IndexOf(ch) >= 0) sb.Append('A');
                else if ("éèêë".IndexOf(ch) >= 0) sb.Append('e');
                else if ("ÉÈÊË".IndexOf(ch) >= 0) sb.Append('E');
                else if ("íìîï".IndexOf(ch) >= 0) sb.Append('i');
                else if ("óòõôö".IndexOf(ch) >= 0) sb.Append('o');
                else if ("úùûü".IndexOf(ch) >= 0) sb.Append('u');
                else if (ch == 'ç') sb.Append('c');
                else if (ch == 'Ç') sb.Append('C');
                else sb.Append(' ');
            }
            string s = sb.ToString();
            return s.Length > 116 ? s.Substring(0, 116) : s;
        }

        public void ShowSimText(string text, string color = "white", float durationSec = 4.0f)
        {
            string safe = ToAsciiSafe(text);
            if (string.IsNullOrEmpty(safe)) return;
            _actions.Enqueue(() =>
            {
                if (_sim == null) return;
                SIMCONNECT_TEXT_TYPE t = SIMCONNECT_TEXT_TYPE.PRINT_WHITE;
                switch ((color ?? "white").ToLowerInvariant())
                {
                    case "green":  t = SIMCONNECT_TEXT_TYPE.PRINT_GREEN; break;
                    case "yellow": t = SIMCONNECT_TEXT_TYPE.PRINT_YELLOW; break;
                    case "red":    t = SIMCONNECT_TEXT_TYPE.PRINT_RED; break;
                    case "cyan":   t = SIMCONNECT_TEXT_TYPE.PRINT_CYAN; break;
                }
                try { _sim.Text(t, durationSec, EVENTS.TextNotice, safe); } catch { }
            });
        }

        private void AddVar(DEFINITIONS def, string name, string unit, SIMCONNECT_DATATYPE type)
        {
            _sim.AddToDataDefinition(def, name, unit, type, 0.0f, SimConnect.SIMCONNECT_UNUSED);
        }

        private void RegisterDefinitions()
        {
            AddVar(DEFINITIONS.Position, "PLANE LATITUDE", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Position, "PLANE LONGITUDE", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Position, "PLANE ALTITUDE", "feet", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Position, "PLANE PITCH DEGREES", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Position, "PLANE BANK DEGREES", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Position, "PLANE HEADING DEGREES TRUE", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            _sim.RegisterDataDefineStruct<SimPositionData>(DEFINITIONS.Position);

            AddVar(DEFINITIONS.Velocity, "VELOCITY BODY X", "feet per second", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Velocity, "VELOCITY BODY Y", "feet per second", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Velocity, "VELOCITY BODY Z", "feet per second", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Velocity, "ROTATION VELOCITY BODY X", "radians per second", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Velocity, "ROTATION VELOCITY BODY Y", "radians per second", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Velocity, "ROTATION VELOCITY BODY Z", "radians per second", SIMCONNECT_DATATYPE.FLOAT64);
            _sim.RegisterDataDefineStruct<SimVelocityData>(DEFINITIONS.Velocity);

            AddVar(DEFINITIONS.Yoke, "ELEVATOR POSITION", "position", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Yoke, "AILERON POSITION", "position", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Yoke, "RUDDER POSITION", "position", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Yoke, "ELEVATOR TRIM POSITION", "radians", SIMCONNECT_DATATYPE.FLOAT64);
            _sim.RegisterDataDefineStruct<SimYokeData>(DEFINITIONS.Yoke);

            AddVar(DEFINITIONS.Power, "GENERAL ENG THROTTLE LEVER POSITION:1", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG THROTTLE LEVER POSITION:2", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG THROTTLE LEVER POSITION:3", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG THROTTLE LEVER POSITION:4", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG PROPELLER LEVER POSITION:1", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG PROPELLER LEVER POSITION:2", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG PROPELLER LEVER POSITION:3", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG PROPELLER LEVER POSITION:4", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG MIXTURE LEVER POSITION:1", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG MIXTURE LEVER POSITION:2", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG MIXTURE LEVER POSITION:3", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Power, "GENERAL ENG MIXTURE LEVER POSITION:4", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            _sim.RegisterDataDefineStruct<SimPowerData>(DEFINITIONS.Power);

            AddVar(DEFINITIONS.Status, "TITLE", null, SIMCONNECT_DATATYPE.STRING128);
            AddVar(DEFINITIONS.Status, "AIRSPEED INDICATED", "knots", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "GROUND VELOCITY", "knots", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "AIRSPEED MACH", "mach", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "PLANE ALT ABOVE GROUND", "feet", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "VERTICAL SPEED", "feet per minute", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "G FORCE", "GForce", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "SIM ON GROUND", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "FLAPS HANDLE INDEX", "number", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "SPOILERS HANDLE POSITION", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "SPOILERS ARMED", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "GEAR HANDLE POSITION", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "BRAKE PARKING POSITION", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "AUTO BRAKE SWITCH CB", "number", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "KOHLSMAN SETTING MB", "millibars", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Status, "ZULU TIME", "seconds", SIMCONNECT_DATATYPE.FLOAT64);

            AddVar(DEFINITIONS.Status, "LIGHT NAV", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT BEACON", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT LANDING", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT TAXI", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT STROBE", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT PANEL", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT RECOGNITION", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT WING", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT LOGO", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "LIGHT CABIN", "Bool", SIMCONNECT_DATATYPE.INT32);

            AddVar(DEFINITIONS.Status, "ELECTRICAL MASTER BATTERY", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "AVIONICS MASTER SWITCH", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "GENERAL ENG MASTER ALTERNATOR:1", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "GENERAL ENG MASTER ALTERNATOR:2", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "PITOT HEAT", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "STRUCTURAL DEICE SWITCH", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Status, "PROP DEICE SWITCH:1", "Bool", SIMCONNECT_DATATYPE.INT32);
            _sim.RegisterDataDefineStruct<SimStatusData>(DEFINITIONS.Status);

            AddVar(DEFINITIONS.EngineSystems, "GENERAL ENG FUEL PUMP SWITCH:1", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "GENERAL ENG FUEL PUMP SWITCH:2", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "GENERAL ENG FUEL VALVE:1", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "GENERAL ENG FUEL VALVE:2", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "FUEL TANK SELECTOR:1", "Enum", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "FUEL TANK SELECTOR:2", "Enum", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "RECIP ENG LEFT MAGNETO:1", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "RECIP ENG RIGHT MAGNETO:1", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "RECIP ENG LEFT MAGNETO:2", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "RECIP ENG RIGHT MAGNETO:2", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "GENERAL ENG STARTER:1", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "GENERAL ENG STARTER:2", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.EngineSystems, "RECIP ENG COWL FLAP POSITION:1", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.EngineSystems, "RECIP ENG COWL FLAP POSITION:2", "percent", SIMCONNECT_DATATYPE.FLOAT64);
            _sim.RegisterDataDefineStruct<SimEngineSystemsData>(DEFINITIONS.EngineSystems);

            AddVar(DEFINITIONS.Avionics, "AUTOPILOT MASTER", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT FLIGHT DIRECTOR ACTIVE", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT THROTTLE ARM", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT HEADING LOCK", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT HEADING LOCK DIR", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT ALTITUDE LOCK", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT ALTITUDE LOCK VAR", "feet", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT VERTICAL HOLD", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT VERTICAL HOLD VAR", "feet/minute", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT AIRSPEED HOLD", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT AIRSPEED HOLD VAR", "knots", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT MACH HOLD", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT MACH HOLD VAR", "number", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT NAV1 LOCK", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT APPROACH HOLD", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT YAW DAMPER", "Bool", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "AUTOPILOT WING LEVELER", "Bool", SIMCONNECT_DATATYPE.INT32);

            AddVar(DEFINITIONS.Avionics, "COM ACTIVE FREQUENCY:1", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "COM STANDBY FREQUENCY:1", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "COM ACTIVE FREQUENCY:2", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "COM STANDBY FREQUENCY:2", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "NAV ACTIVE FREQUENCY:1", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "NAV STANDBY FREQUENCY:1", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "NAV ACTIVE FREQUENCY:2", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "NAV STANDBY FREQUENCY:2", "Frequency BCD16", SIMCONNECT_DATATYPE.INT32);
            AddVar(DEFINITIONS.Avionics, "NAV OBS:1", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Avionics, "NAV OBS:2", "degrees", SIMCONNECT_DATATYPE.FLOAT64);
            AddVar(DEFINITIONS.Avionics, "TRANSPONDER CODE:1", "BCO16", SIMCONNECT_DATATYPE.INT32);
            _sim.RegisterDataDefineStruct<SimAvionicsData>(DEFINITIONS.Avionics);
        }

        private void MapEvents()
        {
            _sim.MapClientEventToSimEvent(EVENTS.FreezeLatLon, "FREEZE_LATITUDE_LONGITUDE_SET");
            _sim.MapClientEventToSimEvent(EVENTS.FreezeAlt, "FREEZE_ALTITUDE_SET");
            _sim.MapClientEventToSimEvent(EVENTS.FreezeAtt, "FREEZE_ATTITUDE_SET");

            _sim.MapClientEventToSimEvent(EVENTS.AxisElevatorSet, "AXIS_ELEVATOR_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ElevatorSet, "ELEVATOR_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ElevUp, "ELEV_UP");
            _sim.MapClientEventToSimEvent(EVENTS.ElevDown, "ELEV_DOWN");
            _sim.MapClientEventToSimEvent(EVENTS.ElevTrimUp, "ELEV_TRIM_UP");
            _sim.MapClientEventToSimEvent(EVENTS.ElevTrimDn, "ELEV_TRIM_DN");
            _sim.MapClientEventToSimEvent(EVENTS.AxisElevTrimSet, "AXIS_ELEV_TRIM_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisAileronsSet, "AXIS_AILERONS_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AileronSet, "AILERON_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AileronsLeft, "AILERONS_LEFT");
            _sim.MapClientEventToSimEvent(EVENTS.AileronsRight, "AILERONS_RIGHT");
            _sim.MapClientEventToSimEvent(EVENTS.AxisRudderSet, "AXIS_RUDDER_SET");
            _sim.MapClientEventToSimEvent(EVENTS.RudderSet, "RUDDER_SET");
            _sim.MapClientEventToSimEvent(EVENTS.RudderLeft, "RUDDER_LEFT");
            _sim.MapClientEventToSimEvent(EVENTS.RudderRight, "RUDDER_RIGHT");
            _sim.MapClientEventToSimEvent(EVENTS.RudderCenter, "RUDDER_CENTER");

            _sim.MapClientEventToSimEvent(EVENTS.AxisThrottleSet, "AXIS_THROTTLE_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisThrottle1Set, "AXIS_THROTTLE1_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisThrottle2Set, "AXIS_THROTTLE2_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisThrottle3Set, "AXIS_THROTTLE3_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisThrottle4Set, "AXIS_THROTTLE4_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ThrottleSet, "THROTTLE_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Throttle1Set, "THROTTLE1_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Throttle2Set, "THROTTLE2_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Throttle3Set, "THROTTLE3_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Throttle4Set, "THROTTLE4_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ThrottleIncr, "THROTTLE_INCR");
            _sim.MapClientEventToSimEvent(EVENTS.ThrottleDecr, "THROTTLE_DECR");
            _sim.MapClientEventToSimEvent(EVENTS.ThrottleIncrSmall, "THROTTLE_INCR_SMALL");
            _sim.MapClientEventToSimEvent(EVENTS.ThrottleDecrSmall, "THROTTLE_DECR_SMALL");
            _sim.MapClientEventToSimEvent(EVENTS.ThrottleFull, "THROTTLE_FULL");
            _sim.MapClientEventToSimEvent(EVENTS.ThrottleCut, "THROTTLE_CUT");

            _sim.MapClientEventToSimEvent(EVENTS.AxisPropellerSet, "AXIS_PROPELLER_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisPropeller1Set, "AXIS_PROPELLER1_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisPropeller2Set, "AXIS_PROPELLER2_SET");
            _sim.MapClientEventToSimEvent(EVENTS.PropPitchSet, "PROP_PITCH_SET");
            _sim.MapClientEventToSimEvent(EVENTS.PropPitchIncr, "PROP_PITCH_INCR");
            _sim.MapClientEventToSimEvent(EVENTS.PropPitchDecr, "PROP_PITCH_DECR");

            _sim.MapClientEventToSimEvent(EVENTS.AxisMixtureSet, "AXIS_MIXTURE_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisMixture1Set, "AXIS_MIXTURE1_SET");
            _sim.MapClientEventToSimEvent(EVENTS.AxisMixture2Set, "AXIS_MIXTURE2_SET");
            _sim.MapClientEventToSimEvent(EVENTS.MixtureSet, "MIXTURE_SET");
            _sim.MapClientEventToSimEvent(EVENTS.MixtureIncr, "MIXTURE_INCR");
            _sim.MapClientEventToSimEvent(EVENTS.MixtureDecr, "MIXTURE_DECR");
            _sim.MapClientEventToSimEvent(EVENTS.MixtureRich, "MIXTURE_RICH");
            _sim.MapClientEventToSimEvent(EVENTS.MixtureLean, "MIXTURE_LEAN");

            _sim.MapClientEventToSimEvent(EVENTS.GearSet, "GEAR_SET");
            _sim.MapClientEventToSimEvent(EVENTS.FlapsIncr, "FLAPS_INCR");
            _sim.MapClientEventToSimEvent(EVENTS.FlapsDecr, "FLAPS_DECR");
            _sim.MapClientEventToSimEvent(EVENTS.SpoilersSet, "SPOILERS_SET");
            _sim.MapClientEventToSimEvent(EVENTS.SpoilersArmToggle, "SPOILERS_ARM_TOGGLE");
            _sim.MapClientEventToSimEvent(EVENTS.ParkingBrakes, "PARKING_BRAKES");
            _sim.MapClientEventToSimEvent(EVENTS.IncreaseAutobrake, "INCREASE_AUTOBRAKE_CONTROL");
            _sim.MapClientEventToSimEvent(EVENTS.DecreaseAutobrake, "DECREASE_AUTOBRAKE_CONTROL");

            _sim.MapClientEventToSimEvent(EVENTS.ToggleNavLights, "TOGGLE_NAV_LIGHTS");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleBeaconLights, "TOGGLE_BEACON_LIGHTS");
            _sim.MapClientEventToSimEvent(EVENTS.LandingLightsSet, "LANDING_LIGHTS_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleTaxiLights, "TOGGLE_TAXI_LIGHTS");
            _sim.MapClientEventToSimEvent(EVENTS.StrobesSet, "STROBES_SET");
            _sim.MapClientEventToSimEvent(EVENTS.PanelLightsToggle, "PANEL_LIGHTS_TOGGLE");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleRecogLights, "TOGGLE_RECOGNITION_LIGHTS");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleWingLights, "TOGGLE_WING_LIGHTS");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleLogoLights, "TOGGLE_LOGO_LIGHTS");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleCabinLights, "TOGGLE_CABIN_LIGHTS");

            _sim.MapClientEventToSimEvent(EVENTS.ToggleMasterBattery, "TOGGLE_MASTER_BATTERY");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleAvionicsMaster, "TOGGLE_AVIONICS_MASTER");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleAlternator1, "TOGGLE_ALTERNATOR1");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleAlternator2, "TOGGLE_ALTERNATOR2");
            _sim.MapClientEventToSimEvent(EVENTS.PitotHeatToggle, "PITOT_HEAT_TOGGLE");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleStructuralDeice, "TOGGLE_STRUCTURAL_DEICE");
            _sim.MapClientEventToSimEvent(EVENTS.TogglePropellerDeice, "TOGGLE_PROPELLER_DEICE");
            _sim.MapClientEventToSimEvent(EVENTS.KohlsmanSet, "KOHLSMAN_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Barometric, "BAROMETRIC");
            _sim.MapClientEventToSimEvent(EVENTS.ZuluHoursSet, "ZULU_HOURS_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ZuluMinutesSet, "ZULU_MINUTES_SET");

            _sim.MapClientEventToSimEvent(EVENTS.ToggleFuelPump1, "TOGGLE_ELECT_FUEL_PUMP1");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleFuelPump2, "TOGGLE_ELECT_FUEL_PUMP2");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleFuelValve1, "TOGGLE_FUEL_VALVE_ENG1");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleFuelValve2, "TOGGLE_FUEL_VALVE_ENG2");
            _sim.MapClientEventToSimEvent(EVENTS.FuelSel1Set, "FUEL_SELECTOR_SET");
            _sim.MapClientEventToSimEvent(EVENTS.FuelSel2Set, "FUEL_SELECTOR_2_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Mag1Off, "MAGNETO1_OFF");
            _sim.MapClientEventToSimEvent(EVENTS.Mag1Right, "MAGNETO1_RIGHT");
            _sim.MapClientEventToSimEvent(EVENTS.Mag1Left, "MAGNETO1_LEFT");
            _sim.MapClientEventToSimEvent(EVENTS.Mag1Both, "MAGNETO1_BOTH");
            _sim.MapClientEventToSimEvent(EVENTS.Mag2Off, "MAGNETO2_OFF");
            _sim.MapClientEventToSimEvent(EVENTS.Mag2Right, "MAGNETO2_RIGHT");
            _sim.MapClientEventToSimEvent(EVENTS.Mag2Left, "MAGNETO2_LEFT");
            _sim.MapClientEventToSimEvent(EVENTS.Mag2Both, "MAGNETO2_BOTH");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleStarter1, "TOGGLE_STARTER1");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleStarter2, "TOGGLE_STARTER2");
            _sim.MapClientEventToSimEvent(EVENTS.CowlFlap1Set, "COWLFLAP1_SET");
            _sim.MapClientEventToSimEvent(EVENTS.CowlFlap2Set, "COWLFLAP2_SET");

            _sim.MapClientEventToSimEvent(EVENTS.ApMaster, "AP_MASTER");
            _sim.MapClientEventToSimEvent(EVENTS.ToggleFlightDirector, "TOGGLE_FLIGHT_DIRECTOR");
            _sim.MapClientEventToSimEvent(EVENTS.AutoThrottleArm, "AUTO_THROTTLE_ARM");
            _sim.MapClientEventToSimEvent(EVENTS.ApHdgHold, "AP_HDG_HOLD");
            _sim.MapClientEventToSimEvent(EVENTS.HeadingBugSet, "HEADING_BUG_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ApAltHold, "AP_ALT_HOLD");
            _sim.MapClientEventToSimEvent(EVENTS.ApAltVarSetEnglish, "AP_ALT_VAR_SET_ENGLISH");
            _sim.MapClientEventToSimEvent(EVENTS.ApVsHold, "AP_VS_HOLD");
            _sim.MapClientEventToSimEvent(EVENTS.ApVsVarSetEnglish, "AP_VS_VAR_SET_ENGLISH");
            _sim.MapClientEventToSimEvent(EVENTS.ApAirspeedHold, "AP_AIRSPEED_HOLD");
            _sim.MapClientEventToSimEvent(EVENTS.ApSpdVarSet, "AP_SPD_VAR_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ApMachHold, "AP_MACH_HOLD");
            _sim.MapClientEventToSimEvent(EVENTS.ApMachVarSet, "AP_MACH_VAR_SET");
            _sim.MapClientEventToSimEvent(EVENTS.ApNav1Hold, "AP_NAV1_HOLD");
            _sim.MapClientEventToSimEvent(EVENTS.ApAprHold, "AP_APR_HOLD");
            _sim.MapClientEventToSimEvent(EVENTS.YawDamperToggle, "YAW_DAMPER_TOGGLE");
            _sim.MapClientEventToSimEvent(EVENTS.ApWingLeveler, "AP_WING_LEVELER");

            _sim.MapClientEventToSimEvent(EVENTS.Com1Set, "COM_RADIO_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Com1StbySet, "COM_STBY_RADIO_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Com1Swap, "COM_STBY_RADIO_SWAP");
            _sim.MapClientEventToSimEvent(EVENTS.Com2Set, "COM2_RADIO_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Com2StbySet, "COM2_STBY_RADIO_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Com2Swap, "COM2_RADIO_SWAP");
            _sim.MapClientEventToSimEvent(EVENTS.Nav1Set, "NAV1_RADIO_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Nav1StbySet, "NAV1_STBY_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Nav1Swap, "NAV1_RADIO_SWAP");
            _sim.MapClientEventToSimEvent(EVENTS.Nav2Set, "NAV2_RADIO_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Nav2StbySet, "NAV2_STBY_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Nav2Swap, "NAV2_RADIO_SWAP");
            _sim.MapClientEventToSimEvent(EVENTS.Vor1Set, "VOR1_SET");
            _sim.MapClientEventToSimEvent(EVENTS.Vor2Set, "VOR2_SET");
            _sim.MapClientEventToSimEvent(EVENTS.XpdrSet, "XPNDR_SET");
        }

        private void SetFlightControlMask(bool mask)
        {
            if (_sim == null) return;
            _sim.ClearNotificationGroup(GROUPS.FlightControlMask);
            if (mask)
            {
                foreach (var ev in MaskedFlightEvents)
                {
                    _sim.AddClientEventToNotificationGroup(GROUPS.FlightControlMask, ev, true);
                }
                _sim.SetNotificationGroupPriority(GROUPS.FlightControlMask, SimConnect.SIMCONNECT_GROUP_PRIORITY_HIGHEST_MASKABLE);
            }
        }

        private void PumpLoop()
        {
            while (_running && _connected)
            {
                _waitHandle.WaitOne(8);
                while (_actions.TryDequeue(out var act))
                {
                    try { act(); } catch { }
                }
                TickChaosLoops();
                FlushPendingOutbound();
                try { _sim?.ReceiveMessage(); }
                catch { HandleDisconnect(); break; }
            }
        }

        private static int CombineMag(int left, int right)
        {
            if (left != 0 && right != 0) return 3;
            if (left != 0) return 2;
            if (right != 0) return 1;
            return 0;
        }

        private Dictionary<string, int> ExtractCockpitMap()
        {
            return new Dictionary<string, int>
            {
                ["gear"] = _lastStatus.GearHandle != 0 ? 1 : 0,
                ["flaps"] = _lastStatus.FlapsIndex,
                ["spoilers"] = (int)(Math.Round(_lastStatus.SpoilersPos / 5.0) * 5),
                ["spoilersArm"] = _lastStatus.SpoilersArmed != 0 ? 1 : 0,
                ["parkBrake"] = _lastStatus.ParkingBrake != 0 ? 1 : 0,
                ["autoBrake"] = _lastStatus.AutoBrake,
                ["qnh16"] = (int)Math.Round(_lastStatus.KohlsmanMb * 16.0),

                ["lNav"] = _lastStatus.LightNav != 0 ? 1 : 0,
                ["lBeacon"] = _lastStatus.LightBeacon != 0 ? 1 : 0,
                ["lLand"] = _lastStatus.LightLanding != 0 ? 1 : 0,
                ["lTaxi"] = _lastStatus.LightTaxi != 0 ? 1 : 0,
                ["lStrobe"] = _lastStatus.LightStrobe != 0 ? 1 : 0,
                ["lPanel"] = _lastStatus.LightPanel != 0 ? 1 : 0,
                ["lRecog"] = _lastStatus.LightRecog != 0 ? 1 : 0,
                ["lWing"] = _lastStatus.LightWing != 0 ? 1 : 0,
                ["lLogo"] = _lastStatus.LightLogo != 0 ? 1 : 0,
                ["lCabin"] = _lastStatus.LightCabin != 0 ? 1 : 0,

                ["battery"] = _lastStatus.Battery != 0 ? 1 : 0,
                ["avionics"] = _lastStatus.Avionics != 0 ? 1 : 0,
                ["alt1"] = _lastStatus.Alt1 != 0 ? 1 : 0,
                ["alt2"] = _lastStatus.Alt2 != 0 ? 1 : 0,
                ["pitot"] = _lastStatus.PitotHeat != 0 ? 1 : 0,
                ["deice"] = _lastStatus.StructDeice != 0 ? 1 : 0,
                ["propDeice"] = _lastStatus.PropDeice != 0 ? 1 : 0,

                ["fuelPump1"] = _lastEng.FuelPump1 != 0 ? 1 : 0,
                ["fuelPump2"] = _lastEng.FuelPump2 != 0 ? 1 : 0,
                ["fuelValve1"] = _lastEng.FuelValve1 != 0 ? 1 : 0,
                ["fuelValve2"] = _lastEng.FuelValve2 != 0 ? 1 : 0,
                ["fuelSel1"] = _lastEng.FuelSel1,
                ["fuelSel2"] = _lastEng.FuelSel2,
                ["mag1"] = CombineMag(_lastEng.MagLeft1, _lastEng.MagRight1),
                ["mag2"] = CombineMag(_lastEng.MagLeft2, _lastEng.MagRight2),
                ["starter1"] = _lastEng.Starter1 != 0 ? 1 : 0,
                ["starter2"] = _lastEng.Starter2 != 0 ? 1 : 0,
                ["cowl1"] = (int)(Math.Round(_lastEng.CowlFlap1 / 5.0) * 5),
                ["cowl2"] = (int)(Math.Round(_lastEng.CowlFlap2 / 5.0) * 5),

                ["apMaster"] = _lastAvionics.ApMaster != 0 ? 1 : 0,
                ["apFd"] = _lastAvionics.ApFlightDir != 0 ? 1 : 0,
                ["apAtArm"] = _lastAvionics.ApAtArm != 0 ? 1 : 0,
                ["apHdgLock"] = _lastAvionics.ApHdgLock != 0 ? 1 : 0,
                ["apHdgBug"] = ((int)Math.Round(_lastAvionics.ApHdgBug) % 360 + 360) % 360,
                ["apAltLock"] = _lastAvionics.ApAltLock != 0 ? 1 : 0,
                ["apAltBug"] = (int)Math.Round(_lastAvionics.ApAltBug),
                ["apVsLock"] = _lastAvionics.ApVsLock != 0 ? 1 : 0,
                ["apVsBug"] = (int)Math.Round(_lastAvionics.ApVsBug),
                ["apSpdLock"] = _lastAvionics.ApSpdLock != 0 ? 1 : 0,
                ["apSpdBug"] = (int)Math.Round(_lastAvionics.ApSpdBug),
                ["apMachLock"] = _lastAvionics.ApMachLock != 0 ? 1 : 0,
                ["apMachBug"] = (int)Math.Round(_lastAvionics.ApMachBug * 100.0),
                ["apNav1"] = _lastAvionics.ApNav1Lock != 0 ? 1 : 0,
                ["apApr"] = _lastAvionics.ApAprLock != 0 ? 1 : 0,
                ["apYd"] = _lastAvionics.ApYawDamper != 0 ? 1 : 0,
                ["apLvl"] = _lastAvionics.ApWingLeveler != 0 ? 1 : 0,

                ["com1Act"] = _lastAvionics.Com1Act,
                ["com1Stby"] = _lastAvionics.Com1Stby,
                ["com2Act"] = _lastAvionics.Com2Act,
                ["com2Stby"] = _lastAvionics.Com2Stby,
                ["nav1Act"] = _lastAvionics.Nav1Act,
                ["nav1Stby"] = _lastAvionics.Nav1Stby,
                ["nav2Act"] = _lastAvionics.Nav2Act,
                ["nav2Stby"] = _lastAvionics.Nav2Stby,
                ["obs1"] = ((int)Math.Round(_lastAvionics.Obs1) % 360 + 360) % 360,
                ["obs2"] = ((int)Math.Round(_lastAvionics.Obs2) % 360 + 360) % 360,
                ["xpdr"] = _lastAvionics.Xpdr
            };
        }

        private void DetectLocalCockpitDiff()
        {
            if (!_hasStatus || !_hasEng || !_hasAvionics) return;
            var current = ExtractCockpitMap();
            if (_localCockpit == null) { _localCockpit = current; return; }

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var kv in current)
            {
                if (_localCockpit.TryGetValue(kv.Key, out int oldVal) && oldVal != kv.Value)
                {
                    _localCockpit[kv.Key] = kv.Value;
                    if (_ignoreLocalDiffUntil.TryGetValue(kv.Key, out long until) && now < until) continue;
                    _pendingOutbound[kv.Key] = kv.Value;
                }
            }
        }

        private void FlushPendingOutbound()
        {
            if (_pendingOutbound.Count == 0) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now - _lastOutboundFlushMs < 90) return;
            _lastOutboundFlushMs = now;

            var list = new List<SysChange>(_pendingOutbound.Count);
            foreach (var kv in _pendingOutbound) list.Add(new SysChange { K = kv.Key, V = kv.Value });
            _pendingOutbound.Clear();
            OnLocalCockpitChanges?.Invoke(list, false);
        }

        public void RequestFullCockpitSnapshot()
        {
            _actions.Enqueue(() =>
            {
                if (!_hasStatus || !_hasEng || !_hasAvionics) return;
                var map = ExtractCockpitMap();
                _localCockpit = map;
                var list = new List<SysChange>(map.Count);
                foreach (var kv in map) list.Add(new SysChange { K = kv.Key, V = kv.Value });
                OnLocalCockpitChanges?.Invoke(list, true);
            });
        }

        public void ApplyRemoteCockpitPatch(List<SysChange> changes)
        {
            if (changes == null || changes.Count == 0) return;
            _actions.Enqueue(() =>
            {
                if (_sim == null || !_hasStatus || !_hasEng || !_hasAvionics) return;
                if (_localCockpit == null) _localCockpit = ExtractCockpitMap();

                long ignoreUntil = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 900;
                foreach (var ch in changes)
                {
                    if (string.IsNullOrEmpty(ch.K)) continue;
                    _ignoreLocalDiffUntil[ch.K] = ignoreUntil;
                    ApplySingleCockpitKey(ch.K, ch.V);
                    _localCockpit[ch.K] = ch.V;
                }
            });
        }

        private void ApplySingleCockpitKey(string key, int val)
        {
            int cur = _localCockpit != null && _localCockpit.TryGetValue(key, out int c) ? c : int.MinValue;
            switch (key)
            {
                case "gear": Transmit(EVENTS.GearSet, (uint)(val != 0 ? 1 : 0)); break;
                case "flaps":
                    if (cur != int.MinValue)
                    {
                        int steps = Math.Min(8, Math.Abs(val - cur));
                        for (int i = 0; i < steps; i++) Transmit(val > cur ? EVENTS.FlapsIncr : EVENTS.FlapsDecr, 0);
                    }
                    break;
                case "spoilers": Transmit(EVENTS.SpoilersSet, (uint)Math.Max(0, Math.Min(16383, Math.Round((val / 100.0) * 16383.0)))); break;
                case "spoilersArm": if (cur != val) Transmit(EVENTS.SpoilersArmToggle, 0); break;
                case "parkBrake": if (cur != val) Transmit(EVENTS.ParkingBrakes, 0); break;
                case "autoBrake":
                    if (cur != int.MinValue)
                    {
                        int steps = Math.Min(6, Math.Abs(val - cur));
                        for (int i = 0; i < steps; i++) Transmit(val > cur ? EVENTS.IncreaseAutobrake : EVENTS.DecreaseAutobrake, 0);
                    }
                    break;
                case "qnh16": if (val > 13000) Transmit(EVENTS.KohlsmanSet, (uint)val); break;

                case "lNav": if (cur != val) Transmit(EVENTS.ToggleNavLights, 0); break;
                case "lBeacon": if (cur != val) Transmit(EVENTS.ToggleBeaconLights, 0); break;
                case "lLand": Transmit(EVENTS.LandingLightsSet, (uint)(val != 0 ? 1 : 0)); break;
                case "lTaxi": if (cur != val) Transmit(EVENTS.ToggleTaxiLights, 0); break;
                case "lStrobe": Transmit(EVENTS.StrobesSet, (uint)(val != 0 ? 1 : 0)); break;
                case "lPanel": if (cur != val) Transmit(EVENTS.PanelLightsToggle, 0); break;
                case "lRecog": if (cur != val) Transmit(EVENTS.ToggleRecogLights, 0); break;
                case "lWing": if (cur != val) Transmit(EVENTS.ToggleWingLights, 0); break;
                case "lLogo": if (cur != val) Transmit(EVENTS.ToggleLogoLights, 0); break;
                case "lCabin": if (cur != val) Transmit(EVENTS.ToggleCabinLights, 0); break;

                case "battery": if (cur != val) Transmit(EVENTS.ToggleMasterBattery, 0); break;
                case "avionics": if (cur != val) Transmit(EVENTS.ToggleAvionicsMaster, 0); break;
                case "alt1": if (cur != val) Transmit(EVENTS.ToggleAlternator1, 0); break;
                case "alt2": if (cur != val) Transmit(EVENTS.ToggleAlternator2, 0); break;
                case "pitot": if (cur != val) Transmit(EVENTS.PitotHeatToggle, 0); break;
                case "deice": if (cur != val) Transmit(EVENTS.ToggleStructuralDeice, 0); break;
                case "propDeice": if (cur != val) Transmit(EVENTS.TogglePropellerDeice, 0); break;

                case "fuelPump1": if (cur != val) Transmit(EVENTS.ToggleFuelPump1, 0); break;
                case "fuelPump2": if (cur != val) Transmit(EVENTS.ToggleFuelPump2, 0); break;
                case "fuelValve1": if (cur != val) Transmit(EVENTS.ToggleFuelValve1, 0); break;
                case "fuelValve2": if (cur != val) Transmit(EVENTS.ToggleFuelValve2, 0); break;
                case "fuelSel1": if (cur != val) Transmit(EVENTS.FuelSel1Set, (uint)Math.Max(0, val)); break;
                case "fuelSel2": if (cur != val) Transmit(EVENTS.FuelSel2Set, (uint)Math.Max(0, val)); break;
                case "mag1":
                    if (val == 0) Transmit(EVENTS.Mag1Off, 0);
                    else if (val == 1) Transmit(EVENTS.Mag1Right, 0);
                    else if (val == 2) Transmit(EVENTS.Mag1Left, 0);
                    else Transmit(EVENTS.Mag1Both, 0);
                    break;
                case "mag2":
                    if (val == 0) Transmit(EVENTS.Mag2Off, 0);
                    else if (val == 1) Transmit(EVENTS.Mag2Right, 0);
                    else if (val == 2) Transmit(EVENTS.Mag2Left, 0);
                    else Transmit(EVENTS.Mag2Both, 0);
                    break;
                case "starter1": if (cur != val) Transmit(EVENTS.ToggleStarter1, 0); break;
                case "starter2": if (cur != val) Transmit(EVENTS.ToggleStarter2, 0); break;
                case "cowl1": Transmit(EVENTS.CowlFlap1Set, (uint)Math.Max(0, Math.Min(16383, Math.Round((val / 100.0) * 16383.0)))); break;
                case "cowl2": Transmit(EVENTS.CowlFlap2Set, (uint)Math.Max(0, Math.Min(16383, Math.Round((val / 100.0) * 16383.0)))); break;

                case "apMaster": if (cur != val) Transmit(EVENTS.ApMaster, 0); break;
                case "apFd": if (cur != val) Transmit(EVENTS.ToggleFlightDirector, 0); break;
                case "apAtArm": if (cur != val) Transmit(EVENTS.AutoThrottleArm, 0); break;
                case "apHdgLock": if (cur != val) Transmit(EVENTS.ApHdgHold, 0); break;
                case "apHdgBug": Transmit(EVENTS.HeadingBugSet, (uint)((val % 360 + 360) % 360)); break;
                case "apAltLock": if (cur != val) Transmit(EVENTS.ApAltHold, 0); break;
                case "apAltBug": Transmit(EVENTS.ApAltVarSetEnglish, (uint)Math.Max(0, val)); break;
                case "apVsLock": if (cur != val) Transmit(EVENTS.ApVsHold, 0); break;
                case "apVsBug": Transmit(EVENTS.ApVsVarSetEnglish, unchecked((uint)val)); break;
                case "apSpdLock": if (cur != val) Transmit(EVENTS.ApAirspeedHold, 0); break;
                case "apSpdBug": Transmit(EVENTS.ApSpdVarSet, (uint)Math.Max(0, val)); break;
                case "apMachLock": if (cur != val) Transmit(EVENTS.ApMachHold, 0); break;
                case "apMachBug": Transmit(EVENTS.ApMachVarSet, (uint)Math.Max(0, val)); break;
                case "apNav1": if (cur != val) Transmit(EVENTS.ApNav1Hold, 0); break;
                case "apApr": if (cur != val) Transmit(EVENTS.ApAprHold, 0); break;
                case "apYd": if (cur != val) Transmit(EVENTS.YawDamperToggle, 0); break;
                case "apLvl": if (cur != val) Transmit(EVENTS.ApWingLeveler, 0); break;

                case "com1Act": if (val > 0) Transmit(EVENTS.Com1Set, (uint)val); break;
                case "com1Stby": if (val > 0) Transmit(EVENTS.Com1StbySet, (uint)val); break;
                case "com2Act": if (val > 0) Transmit(EVENTS.Com2Set, (uint)val); break;
                case "com2Stby": if (val > 0) Transmit(EVENTS.Com2StbySet, (uint)val); break;
                case "nav1Act": if (val > 0) Transmit(EVENTS.Nav1Set, (uint)val); break;
                case "nav1Stby": if (val > 0) Transmit(EVENTS.Nav1StbySet, (uint)val); break;
                case "nav2Act": if (val > 0) Transmit(EVENTS.Nav2Set, (uint)val); break;
                case "nav2Stby": if (val > 0) Transmit(EVENTS.Nav2StbySet, (uint)val); break;
                case "obs1": Transmit(EVENTS.Vor1Set, (uint)((val % 360 + 360) % 360)); break;
                case "obs2": Transmit(EVENTS.Vor2Set, (uint)((val % 360 + 360) % 360)); break;
                case "xpdr": Transmit(EVENTS.XpdrSet, (uint)val); break;
            }
        }

        private void OnRecvData(SimConnect sender, SIMCONNECT_RECV_SIMOBJECT_DATA data)
        {
            switch ((REQUESTS)data.dwRequestID)
            {
                case REQUESTS.Position:      _lastPos = (SimPositionData)data.dwData[0]; _hasPos = true; break;
                case REQUESTS.Velocity:      _lastVel = (SimVelocityData)data.dwData[0]; _hasVel = true; break;
                case REQUESTS.Yoke:          _lastYoke = (SimYokeData)data.dwData[0]; _hasYoke = true; break;
                case REQUESTS.Power:         _lastPower = (SimPowerData)data.dwData[0]; _hasPower = true; break;
                case REQUESTS.Status:        _lastStatus = (SimStatusData)data.dwData[0]; _hasStatus = true; DetectLocalCockpitDiff(); break;
                case REQUESTS.EngineSystems: _lastEng = (SimEngineSystemsData)data.dwData[0]; _hasEng = true; DetectLocalCockpitDiff(); break;
                case REQUESTS.Avionics:      _lastAvionics = (SimAvionicsData)data.dwData[0]; _hasAvionics = true; DetectLocalCockpitDiff(); break;
            }

            if (_hasPos && _hasVel && _hasYoke && _hasPower && _hasStatus && _hasEng && _hasAvionics)
            {
                bool snap = _snapNextTelemetry;
                if (snap) _snapNextTelemetry = false;

                OnTelemetrySample?.Invoke(new FlightTelemetry
                {
                    Lat = _lastPos.Latitude, Lon = _lastPos.Longitude, Alt = _lastPos.Altitude,
                    Pitch = _lastPos.Pitch, Bank = _lastPos.Bank, Hdg = _lastPos.Heading,
                    Vx = _lastVel.VelX, Vy = _lastVel.VelY, Vz = _lastVel.VelZ,
                    Rx = _lastVel.RotX, Ry = _lastVel.RotY, Rz = _lastVel.RotZ,

                    Elv = _lastYoke.Elevator, Ail = _lastYoke.Aileron, Rud = _lastYoke.Rudder, Trim = _lastYoke.ElevatorTrim,
                    Thr1 = _lastPower.Throttle1, Thr2 = _lastPower.Throttle2, Thr3 = _lastPower.Throttle3, Thr4 = _lastPower.Throttle4,
                    Prop1 = _lastPower.Prop1, Prop2 = _lastPower.Prop2, Prop3 = _lastPower.Prop3, Prop4 = _lastPower.Prop4,
                    Mix1 = _lastPower.Mix1, Mix2 = _lastPower.Mix2, Mix3 = _lastPower.Mix3, Mix4 = _lastPower.Mix4,

                    Title = (_lastStatus.Title ?? string.Empty).Trim(),
                    Ias = _lastStatus.AirspeedIndicated, Gs = _lastStatus.GroundVelocity,
                    Mach = _lastStatus.AirspeedMach, Agl = _lastStatus.AltitudeAgl, Vs = _lastStatus.VerticalSpeed,
                    GForce = _lastStatus.GForce, OnGround = _lastStatus.OnGround,
                    Flaps = _lastStatus.FlapsIndex, Spoilers = _lastStatus.SpoilersPos, SpoilersArm = _lastStatus.SpoilersArmed,
                    Gear = _lastStatus.GearHandle, ParkBrake = _lastStatus.ParkingBrake, AutoBrake = _lastStatus.AutoBrake,
                    QnhMb = _lastStatus.KohlsmanMb, ZuluSec = _lastStatus.ZuluSeconds,

                    LNav = _lastStatus.LightNav, LBeacon = _lastStatus.LightBeacon, LLand = _lastStatus.LightLanding,
                    LTaxi = _lastStatus.LightTaxi, LStrobe = _lastStatus.LightStrobe, LPanel = _lastStatus.LightPanel,
                    LRecog = _lastStatus.LightRecog, LWing = _lastStatus.LightWing, LLogo = _lastStatus.LightLogo,
                    LCabin = _lastStatus.LightCabin,

                    Battery = _lastStatus.Battery, Avionics = _lastStatus.Avionics,
                    Alt1 = _lastStatus.Alt1, Alt2 = _lastStatus.Alt2,
                    Pitot = _lastStatus.PitotHeat, Deice = _lastStatus.StructDeice, PropDeice = _lastStatus.PropDeice,

                    FuelPump1 = _lastEng.FuelPump1, FuelPump2 = _lastEng.FuelPump2,
                    FuelValve1 = _lastEng.FuelValve1, FuelValve2 = _lastEng.FuelValve2,
                    Mag1 = CombineMag(_lastEng.MagLeft1, _lastEng.MagRight1),
                    Mag2 = CombineMag(_lastEng.MagLeft2, _lastEng.MagRight2),
                    Starter1 = _lastEng.Starter1, Starter2 = _lastEng.Starter2,
                    Cowl1 = _lastEng.CowlFlap1, Cowl2 = _lastEng.CowlFlap2,

                    ApMaster = _lastAvionics.ApMaster, ApFd = _lastAvionics.ApFlightDir, ApAtArm = _lastAvionics.ApAtArm,
                    ApHdgLock = _lastAvionics.ApHdgLock, ApHdgBug = _lastAvionics.ApHdgBug,
                    ApAltLock = _lastAvionics.ApAltLock, ApAltBug = _lastAvionics.ApAltBug,
                    ApVsLock = _lastAvionics.ApVsLock, ApVsBug = _lastAvionics.ApVsBug,
                    ApSpdLock = _lastAvionics.ApSpdLock, ApSpdBug = _lastAvionics.ApSpdBug,
                    ApMachLock = _lastAvionics.ApMachLock, ApMachBug = _lastAvionics.ApMachBug,
                    ApNav1 = _lastAvionics.ApNav1Lock, ApApr = _lastAvionics.ApAprLock,
                    ApYd = _lastAvionics.ApYawDamper, ApLvl = _lastAvionics.ApWingLeveler,

                    Com1Act = _lastAvionics.Com1Act, Com1Stby = _lastAvionics.Com1Stby,
                    Com2Act = _lastAvionics.Com2Act, Com2Stby = _lastAvionics.Com2Stby,
                    Nav1Act = _lastAvionics.Nav1Act, Nav1Stby = _lastAvionics.Nav1Stby,
                    Nav2Act = _lastAvionics.Nav2Act, Nav2Stby = _lastAvionics.Nav2Stby,
                    Obs1 = _lastAvionics.Obs1, Obs2 = _lastAvionics.Obs2, Xpdr = _lastAvionics.Xpdr,

                    Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }, snap);
            }
        }

        private void Transmit(EVENTS evt, uint value)
        {
            _sim?.TransmitClientEvent(SimConnect.SIMCONNECT_OBJECT_ID_USER, evt, value, PRIORITY.HIGHEST, SIMCONNECT_EVENT_FLAG.GROUPID_IS_PRIORITY);
        }

        public void SetFrozen(bool freeze, FlightTelemetry handoverSnapshot = null)
        {
            _actions.Enqueue(() =>
            {
                if (_sim == null) return;
                if (freeze) StopAllChaosLoopsInternal();
                else if (handoverSnapshot != null)
                {
                    WritePositionAndVelocity(handoverSnapshot);
                    WritePower(handoverSnapshot);
                }

                SetFlightControlMask(freeze);
                if (_isFrozen == freeze) return;

                uint v = freeze ? 1u : 0u;
                Transmit(EVENTS.FreezeLatLon, v);
                Transmit(EVENTS.FreezeAlt, v);
                Transmit(EVENTS.FreezeAtt, v);
                _isFrozen = freeze;

                Console.WriteLine(freeze
                    ? "[Modo PM] Fisica congelada + eixos bloqueados. Botoes, MCP e Checklist livres."
                    : "[Modo PF] Voce esta no comando exclusivo do manche e das manetes.");
            });
        }

        private void WritePositionAndVelocity(FlightTelemetry s)
        {
            _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, new SimPositionData
            {
                Latitude = s.Lat, Longitude = s.Lon, Altitude = s.Alt,
                Pitch = s.Pitch, Bank = s.Bank, Heading = s.Hdg
            });

            _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, new SimVelocityData
            {
                VelX = s.Vx, VelY = s.Vy, VelZ = s.Vz,
                RotX = s.Rx, RotY = s.Ry, RotZ = s.Rz
            });
        }

        private void WritePower(FlightTelemetry s)
        {
            _sim.SetDataOnSimObject(DEFINITIONS.Power, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, new SimPowerData
            {
                Throttle1 = s.Thr1, Throttle2 = s.Thr2, Throttle3 = s.Thr3, Throttle4 = s.Thr4,
                Prop1 = s.Prop1, Prop2 = s.Prop2, Prop3 = s.Prop3, Prop4 = s.Prop4,
                Mix1 = s.Mix1, Mix2 = s.Mix2, Mix3 = s.Mix3, Mix4 = s.Mix4
            });
        }

        public void ApplyRemoteFlightState(FlightTelemetry s)
        {
            _actions.Enqueue(() =>
            {
                if (_sim == null) return;
                WritePositionAndVelocity(s);
                _sim.SetDataOnSimObject(DEFINITIONS.Yoke, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, new SimYokeData
                {
                    Elevator = s.Elv, Aileron = s.Ail, Rudder = s.Rud, ElevatorTrim = s.Trim
                });
                WritePower(s);
            });
        }

        public void ExecuteDirectCommand(string command, int value)
        {
            _actions.Enqueue(() =>
            {
                if (_sim == null || string.IsNullOrEmpty(command)) return;
                if (DirectCommandMap.TryGetValue(command, out EVENTS evt))
                {
                    Transmit(evt, unchecked((uint)value));
                }
            });
        }

        // Aproximacao Rapida para Final (salva checkpoint + posiciona alinhado + dispara SNAP)
        public void TeleportToApproach(FlightTelemetry target)
        {
            if (target == null) return;
            _actions.Enqueue(() =>
            {
                if (_sim == null || _isFrozen || !_hasPos || !_hasVel) return;
                SaveCheckpointInternal(force: true);
                StopAllChaosLoopsInternal();

                var pos = new SimPositionData
                {
                    Latitude = target.Lat,
                    Longitude = target.Lon,
                    Altitude = target.Alt,
                    Pitch = -1.5,
                    Bank = 0.0,
                    Heading = target.Hdg
                };
                double speedFps = (target.Ias > 60 ? target.Ias : 145.0) * 1.68781;
                var vel = new SimVelocityData
                {
                    VelX = 0.0,
                    VelY = -12.0, // ~720 fpm suave na rampa de 3 graus
                    VelZ = speedFps,
                    RotX = 0.0,
                    RotY = 0.0,
                    RotZ = 0.0
                };

                _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, pos);
                _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                _sim.SetDataOnSimObject(DEFINITIONS.Power, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, new SimPowerData
                {
                    Throttle1 = 62, Throttle2 = 62, Throttle3 = 62, Throttle4 = 62,
                    Prop1 = 100, Prop2 = 100, Prop3 = 100, Prop4 = 100,
                    Mix1 = 100, Mix2 = 100, Mix3 = 100, Mix4 = 100
                });

                _snapNextTelemetry = true;
            });
        }

        // =====================================================================
        // MOD MENU v2: CHECKPOINT, BREAK RAPIDO, SNAP E EFEITOS SINCRONIZADOS
        // =====================================================================
        private void SaveCheckpointInternal(bool force = false)
        {
            if (!_hasPos || !_hasVel || !_hasPower || !_hasStatus) return;
            if (!force && _checkpoint != null && (_chaosAfterburner || _chaosZeroG || _chaosLunarG || _chaosTurbulence || _chaosDisco))
            {
                return; // Nao sobrescreve checkpoint limpo enquanto caos ja esta ativo
            }
            _checkpoint = new FlightCheckpoint
            {
                Pos = _lastPos,
                Vel = _lastVel,
                Power = _lastPower,
                LNav = _lastStatus.LightNav,
                LBeacon = _lastStatus.LightBeacon,
                LLand = _lastStatus.LightLanding,
                LTaxi = _lastStatus.LightTaxi,
                LStrobe = _lastStatus.LightStrobe,
                LPanel = _lastStatus.LightPanel,
                LCabin = _lastStatus.LightCabin,
                Battery = _lastStatus.Battery,
                Avionics = _lastStatus.Avionics
            };
        }

        private void RestoreLightsAndElecFromCheckpoint()
        {
            if (_checkpoint == null || !_hasStatus) return;
            if (_lastStatus.Battery != _checkpoint.Battery) Transmit(EVENTS.ToggleMasterBattery, 0);
            if (_lastStatus.Avionics != _checkpoint.Avionics) Transmit(EVENTS.ToggleAvionicsMaster, 0);
            if (_lastStatus.LightNav != _checkpoint.LNav) Transmit(EVENTS.ToggleNavLights, 0);
            if (_lastStatus.LightBeacon != _checkpoint.LBeacon) Transmit(EVENTS.ToggleBeaconLights, 0);
            if (_lastStatus.LightLanding != _checkpoint.LLand) Transmit(EVENTS.LandingLightsSet, (uint)(_checkpoint.LLand != 0 ? 1 : 0));
            if (_lastStatus.LightTaxi != _checkpoint.LTaxi) Transmit(EVENTS.ToggleTaxiLights, 0);
            if (_lastStatus.LightStrobe != _checkpoint.LStrobe) Transmit(EVENTS.StrobesSet, (uint)(_checkpoint.LStrobe != 0 ? 1 : 0));
            if (_lastStatus.LightPanel != _checkpoint.LPanel) Transmit(EVENTS.PanelLightsToggle, 0);
            if (_lastStatus.LightCabin != _checkpoint.LCabin) Transmit(EVENTS.ToggleCabinLights, 0);
        }

        private void StopAllChaosLoopsInternal()
        {
            bool wasDisco = _chaosDisco;
            _chaosAfterburner = false;
            _chaosZeroG = false;
            _chaosLunarG = false;
            _chaosTurbulence = false;
            _chaosDisco = false;
            _jatoUntilMs = 0;
            if (wasDisco) RestoreLightsAndElecFromCheckpoint();
        }

        private void TickChaosLoops()
        {
            if (_sim == null || _isFrozen || !_hasPos || !_hasVel) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            bool jatoActive = _jatoUntilMs > now;
            if ((_chaosAfterburner || _chaosZeroG || _chaosLunarG || _chaosTurbulence || jatoActive) && now - _lastChaosTickMs >= 75)
            {
                _lastChaosTickMs = now;
                var vel = _lastVel;
                var pos = _lastPos;
                bool writeVel = false;
                bool writePos = false;

                if (_chaosAfterburner)
                {
                    vel.VelZ = Math.Min(2100.0, vel.VelZ + 28.0);
                    writeVel = true;
                }
                if (jatoActive)
                {
                    vel.VelZ = Math.Min(500.0, vel.VelZ + 22.0);
                    vel.VelY = Math.Max(vel.VelY, 22.0);
                    writeVel = true;
                }
                if (_chaosZeroG)
                {
                    vel.VelY = 0.0; vel.RotX = 0.0; vel.RotY = 0.0; vel.RotZ = 0.0;
                    pos.Pitch = 0.0; pos.Bank = 0.0;
                    writeVel = true; writePos = true;
                }
                else if (_chaosLunarG)
                {
                    // Reduz velocidade de queda para efeito gravidade lunar
                    if (vel.VelY < -3.0) { vel.VelY *= 0.45; writeVel = true; }
                }
                if (_chaosTurbulence)
                {
                    vel.RotX += (_rng.NextDouble() - 0.5) * 0.9;
                    vel.RotZ += (_rng.NextDouble() - 0.5) * 1.4;
                    vel.VelY += (_rng.NextDouble() - 0.5) * 18.0;
                    writeVel = true;
                }

                if (writePos) _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, pos);
                if (writeVel) _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
            }

            if (_chaosDisco && now - _lastDiscoTickMs >= 220)
            {
                _lastDiscoTickMs = now;
                EVENTS[] party = { EVENTS.ToggleNavLights, EVENTS.ToggleBeaconLights, EVENTS.ToggleTaxiLights, EVENTS.PanelLightsToggle, EVENTS.ToggleCabinLights };
                Transmit(party[_rng.Next(party.Length)], 0);
                Transmit(EVENTS.LandingLightsSet, (uint)_rng.Next(2));
                Transmit(EVENTS.StrobesSet, (uint)_rng.Next(2));
            }
        }

        public void ExecuteModAction(string action, int value)
        {
            _actions.Enqueue(() =>
            {
                if (_sim == null || _isFrozen || !_hasPos || !_hasVel) return;
                Console.WriteLine($"[MOD MENU v2] Executando: {action} ({value})");

                if (action == "SAVE_CHECKPOINT")
                {
                    SaveCheckpointInternal(force: true);
                    return;
                }

                if (action == "STOP_LOOPS")
                {
                    StopAllChaosLoopsInternal();
                    return;
                }

                if (action == "BREAK_REVERT")
                {
                    StopAllChaosLoopsInternal();
                    if (_checkpoint != null)
                    {
                        _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, _checkpoint.Pos);
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, _checkpoint.Vel);
                        _sim.SetDataOnSimObject(DEFINITIONS.Power, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, _checkpoint.Power);
                        RestoreLightsAndElecFromCheckpoint();
                    }
                    else
                    {
                        ExecuteRescueLevelInternal();
                    }
                    _snapNextTelemetry = true;
                    return;
                }

                if (action == "RESCUE_LEVEL")
                {
                    ExecuteRescueLevelInternal();
                    _snapNextTelemetry = true;
                    return;
                }

                // Salva checkpoint automaticamente antes de qualquer efeito
                SaveCheckpointInternal(force: false);

                var pos = _lastPos;
                var vel = _lastVel;

                switch (action)
                {
                    case "BOOST_SPEED":
                        vel.VelZ += (value > 0 ? value : 250) * 1.68781;
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        _snapNextTelemetry = true;
                        break;

                    case "JATO_TAKEOFF":
                        _jatoUntilMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 5000;
                        break;

                    case "BARREL_ROLL":
                        vel.RotZ = 4.6;
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        break;

                    case "BACKFLIP":
                        vel.RotX = -3.8;
                        vel.VelY += 35.0;
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        break;

                    case "INVERT_180":
                        double nextBank = pos.Bank + 180.0;
                        if (nextBank > 180.0) nextBank -= 360.0;
                        pos.Bank = nextBank;
                        _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, pos);
                        _snapNextTelemetry = true;
                        break;

                    case "KANGAROO_HOP":
                        pos.Altitude += 10.0;
                        vel.VelY = 58.0;
                        _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, pos);
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        _snapNextTelemetry = true;
                        break;

                    case "ROCKET_JUMP":
                        pos.Altitude += 25.0;
                        vel.VelY = 145.0;
                        _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, pos);
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        _snapNextTelemetry = true;
                        break;

                    case "TELEPORT_SKY":
                        pos.Altitude += (value > 0 ? value : 15000);
                        pos.Pitch = 0.0; pos.Bank = 0.0;
                        if (vel.VelZ < 240.0) vel.VelZ = 270.0;
                        vel.VelY = 0.0;
                        _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, pos);
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        _snapNextTelemetry = true;
                        break;

                    case "CROSSWIND_GUST":
                        vel.VelX += (_rng.Next(2) == 0 ? 1 : -1) * 55.0;
                        vel.RotZ += (_rng.NextDouble() - 0.5) * 1.2;
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        break;

                    case "AIR_BRAKE_STOP":
                        vel.VelX = 0; vel.VelY = 0; vel.VelZ = 0;
                        vel.RotX = 0; vel.RotY = 0; vel.RotZ = 0;
                        _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
                        _snapNextTelemetry = true;
                        break;

                    case "ENGINE_PRANK":
                        var cut = _lastPower;
                        cut.Throttle1 = 0; cut.Throttle2 = 0; cut.Throttle3 = 0; cut.Throttle4 = 0;
                        cut.Mix1 = 0; cut.Mix2 = 0; cut.Mix3 = 0; cut.Mix4 = 0;
                        _sim.SetDataOnSimObject(DEFINITIONS.Power, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, cut);
                        break;

                    case "BLACKOUT_PRANK":
                        if (_hasStatus)
                        {
                            if (_lastStatus.Battery != 0) Transmit(EVENTS.ToggleMasterBattery, 0);
                            if (_lastStatus.Avionics != 0) Transmit(EVENTS.ToggleAvionicsMaster, 0);
                            if (_lastStatus.LightPanel != 0) Transmit(EVENTS.PanelLightsToggle, 0);
                            if (_lastStatus.LightCabin != 0) Transmit(EVENTS.ToggleCabinLights, 0);
                            Transmit(EVENTS.LandingLightsSet, 0);
                            Transmit(EVENTS.StrobesSet, 0);
                        }
                        break;

                    case "TOGGLE_AFTERBURNER": _chaosAfterburner = value != 0; break;
                    case "TOGGLE_ZERO_G":      _chaosZeroG = value != 0; break;
                    case "TOGGLE_LUNAR_G":     _chaosLunarG = value != 0; break;
                    case "TOGGLE_TURBULENCE":  _chaosTurbulence = value != 0; break;
                    case "TOGGLE_DISCO":
                        bool nextDisco = value != 0;
                        if (_chaosDisco && !nextDisco) RestoreLightsAndElecFromCheckpoint();
                        _chaosDisco = nextDisco;
                        break;
                }
            });
        }

        private void ExecuteRescueLevelInternal()
        {
            StopAllChaosLoopsInternal();
            var pos = _lastPos;
            if (_hasStatus && _lastStatus.AltitudeAgl < 1500.0) pos.Altitude += 2500.0;
            pos.Pitch = 0.0; pos.Bank = 0.0;

            var vel = new SimVelocityData { VelX = 0, VelY = 0, VelZ = 275.0, RotX = 0, RotY = 0, RotZ = 0 };
            _sim.SetDataOnSimObject(DEFINITIONS.Position, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, pos);
            _sim.SetDataOnSimObject(DEFINITIONS.Velocity, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, vel);
            _sim.SetDataOnSimObject(DEFINITIONS.Power, SimConnect.SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_DATA_SET_FLAG.DEFAULT, new SimPowerData
            {
                Throttle1 = 75, Throttle2 = 75, Throttle3 = 75, Throttle4 = 75,
                Prop1 = 100, Prop2 = 100, Prop3 = 100, Prop4 = 100,
                Mix1 = 100, Mix2 = 100, Mix3 = 100, Mix4 = 100
            });
            if (_hasStatus)
            {
                if (_lastStatus.Battery == 0) Transmit(EVENTS.ToggleMasterBattery, 0);
                if (_lastStatus.Avionics == 0) Transmit(EVENTS.ToggleAvionicsMaster, 0);
            }
        }

        private void HandleDisconnect()
        {
            if (!_connected) return;
            _connected = false;
            _running = false;
            _isFrozen = false;
            StopAllChaosLoopsInternal();
            CleanupSim();
            Console.WriteLine("[SimConnect] FSX encerrado ou desconectado.");
            OnDisconnected?.Invoke();
        }

        private void CleanupSim() { try { _sim?.Dispose(); } catch { } _sim = null; }

        public void Dispose()
        {
            if (_connected)
            {
                try
                {
                    SetFlightControlMask(false);
                    if (_isFrozen)
                    {
                        Transmit(EVENTS.FreezeLatLon, 0);
                        Transmit(EVENTS.FreezeAlt, 0);
                        Transmit(EVENTS.FreezeAtt, 0);
                    }
                }
                catch { }
            }
            _running = false;
            _connected = false;
            StopAllChaosLoopsInternal();
            CleanupSim();
            _waitHandle.Dispose();
        }
    }
}
