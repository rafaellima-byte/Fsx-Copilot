using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace FsxCoPilotBridge
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    public struct SimPositionData
    {
        public double Latitude;
        public double Longitude;
        public double Altitude;
        public double Pitch;
        public double Bank;
        public double Heading;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    public struct SimVelocityData
    {
        public double VelX;
        public double VelY;
        public double VelZ;
        public double RotX;
        public double RotY;
        public double RotZ;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    public struct SimYokeData
    {
        public double Elevator;
        public double Aileron;
        public double Rudder;
        public double ElevatorTrim;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    public struct SimPowerData
    {
        public double Throttle1;
        public double Throttle2;
        public double Throttle3;
        public double Throttle4;
        public double Prop1;
        public double Prop2;
        public double Prop3;
        public double Prop4;
        public double Mix1;
        public double Mix2;
        public double Mix3;
        public double Mix4;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    public struct SimStatusData
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Title;
        public double AirspeedIndicated;
        public double GroundVelocity;
        public double AirspeedMach;
        public double AltitudeAgl;
        public double VerticalSpeed;
        public double GForce;
        public int OnGround;
        public int FlapsIndex;
        public double SpoilersPos;
        public int SpoilersArmed;
        public int GearHandle;
        public int ParkingBrake;
        public int AutoBrake;
        public double KohlsmanMb;
        public double ZuluSeconds;

        public int LightNav;
        public int LightBeacon;
        public int LightLanding;
        public int LightTaxi;
        public int LightStrobe;
        public int LightPanel;
        public int LightRecog;
        public int LightWing;
        public int LightLogo;
        public int LightCabin;

        public int Battery;
        public int Avionics;
        public int Alt1;
        public int Alt2;
        public int PitotHeat;
        public int StructDeice;
        public int PropDeice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    public struct SimEngineSystemsData
    {
        public int FuelPump1;
        public int FuelPump2;
        public int FuelValve1;
        public int FuelValve2;
        public int FuelSel1;
        public int FuelSel2;
        public int MagLeft1;
        public int MagRight1;
        public int MagLeft2;
        public int MagRight2;
        public int Starter1;
        public int Starter2;
        public double CowlFlap1;
        public double CowlFlap2;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    public struct SimAvionicsData
    {
        public int ApMaster;
        public int ApFlightDir;
        public int ApAtArm;
        public int ApHdgLock;
        public double ApHdgBug;
        public int ApAltLock;
        public double ApAltBug;
        public int ApVsLock;
        public double ApVsBug;
        public int ApSpdLock;
        public double ApSpdBug;
        public int ApMachLock;
        public double ApMachBug;
        public int ApNav1Lock;
        public int ApAprLock;
        public int ApYawDamper;
        public int ApWingLeveler;

        public int Com1Act;
        public int Com1Stby;
        public int Com2Act;
        public int Com2Stby;
        public int Nav1Act;
        public int Nav1Stby;
        public int Nav2Act;
        public int Nav2Stby;
        public double Obs1;
        public double Obs2;
        public int Xpdr;
    }

    [DataContract]
    public class SysChange
    {
        [DataMember(Name = "k")] public string K { get; set; }
        [DataMember(Name = "v")] public int V { get; set; }
    }

    [DataContract]
    public class ChecklistItemDto
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "text")] public string Text { get; set; }
    }

    [DataContract]
    public class ChecklistPhaseDto
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "items")] public List<ChecklistItemDto> Items { get; set; }
    }

    [DataContract]
    public class ChecklistTemplateDto
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "phases")] public List<ChecklistPhaseDto> Phases { get; set; }
    }

    [DataContract]
    public class FlightTelemetry
    {
        [DataMember(Name = "lat")] public double Lat { get; set; }
        [DataMember(Name = "lon")] public double Lon { get; set; }
        [DataMember(Name = "alt")] public double Alt { get; set; }
        [DataMember(Name = "pitch")] public double Pitch { get; set; }
        [DataMember(Name = "bank")] public double Bank { get; set; }
        [DataMember(Name = "hdg")] public double Hdg { get; set; }
        [DataMember(Name = "vx")] public double Vx { get; set; }
        [DataMember(Name = "vy")] public double Vy { get; set; }
        [DataMember(Name = "vz")] public double Vz { get; set; }
        [DataMember(Name = "rx")] public double Rx { get; set; }
        [DataMember(Name = "ry")] public double Ry { get; set; }
        [DataMember(Name = "rz")] public double Rz { get; set; }

        [DataMember(Name = "elv")] public double Elv { get; set; }
        [DataMember(Name = "ail")] public double Ail { get; set; }
        [DataMember(Name = "rud")] public double Rud { get; set; }
        [DataMember(Name = "trim")] public double Trim { get; set; }
        [DataMember(Name = "thr1")] public double Thr1 { get; set; }
        [DataMember(Name = "thr2")] public double Thr2 { get; set; }
        [DataMember(Name = "thr3")] public double Thr3 { get; set; }
        [DataMember(Name = "thr4")] public double Thr4 { get; set; }
        [DataMember(Name = "prop1")] public double Prop1 { get; set; }
        [DataMember(Name = "prop2")] public double Prop2 { get; set; }
        [DataMember(Name = "prop3")] public double Prop3 { get; set; }
        [DataMember(Name = "prop4")] public double Prop4 { get; set; }
        [DataMember(Name = "mix1")] public double Mix1 { get; set; }
        [DataMember(Name = "mix2")] public double Mix2 { get; set; }
        [DataMember(Name = "mix3")] public double Mix3 { get; set; }
        [DataMember(Name = "mix4")] public double Mix4 { get; set; }

        [DataMember(Name = "title")] public string Title { get; set; }
        [DataMember(Name = "ias")] public double Ias { get; set; }
        [DataMember(Name = "gs")] public double Gs { get; set; }
        [DataMember(Name = "mach")] public double Mach { get; set; }
        [DataMember(Name = "agl")] public double Agl { get; set; }
        [DataMember(Name = "vs")] public double Vs { get; set; }
        [DataMember(Name = "gForce")] public double GForce { get; set; }
        [DataMember(Name = "onGround")] public int OnGround { get; set; }
        [DataMember(Name = "flaps")] public int Flaps { get; set; }
        [DataMember(Name = "spoilers")] public double Spoilers { get; set; }
        [DataMember(Name = "spoilersArm")] public int SpoilersArm { get; set; }
        [DataMember(Name = "gear")] public int Gear { get; set; }
        [DataMember(Name = "parkBrake")] public int ParkBrake { get; set; }
        [DataMember(Name = "autoBrake")] public int AutoBrake { get; set; }
        [DataMember(Name = "qnhMb")] public double QnhMb { get; set; }
        [DataMember(Name = "zuluSec")] public double ZuluSec { get; set; }

        [DataMember(Name = "lNav")] public int LNav { get; set; }
        [DataMember(Name = "lBeacon")] public int LBeacon { get; set; }
        [DataMember(Name = "lLand")] public int LLand { get; set; }
        [DataMember(Name = "lTaxi")] public int LTaxi { get; set; }
        [DataMember(Name = "lStrobe")] public int LStrobe { get; set; }
        [DataMember(Name = "lPanel")] public int LPanel { get; set; }
        [DataMember(Name = "lRecog")] public int LRecog { get; set; }
        [DataMember(Name = "lWing")] public int LWing { get; set; }
        [DataMember(Name = "lLogo")] public int LLogo { get; set; }
        [DataMember(Name = "lCabin")] public int LCabin { get; set; }

        [DataMember(Name = "battery")] public int Battery { get; set; }
        [DataMember(Name = "avionics")] public int Avionics { get; set; }
        [DataMember(Name = "alt1")] public int Alt1 { get; set; }
        [DataMember(Name = "alt2")] public int Alt2 { get; set; }
        [DataMember(Name = "pitot")] public int Pitot { get; set; }
        [DataMember(Name = "deice")] public int Deice { get; set; }
        [DataMember(Name = "propDeice")] public int PropDeice { get; set; }

        [DataMember(Name = "fuelPump1")] public int FuelPump1 { get; set; }
        [DataMember(Name = "fuelPump2")] public int FuelPump2 { get; set; }
        [DataMember(Name = "fuelValve1")] public int FuelValve1 { get; set; }
        [DataMember(Name = "fuelValve2")] public int FuelValve2 { get; set; }
        [DataMember(Name = "mag1")] public int Mag1 { get; set; }
        [DataMember(Name = "mag2")] public int Mag2 { get; set; }
        [DataMember(Name = "starter1")] public int Starter1 { get; set; }
        [DataMember(Name = "starter2")] public int Starter2 { get; set; }
        [DataMember(Name = "cowl1")] public double Cowl1 { get; set; }
        [DataMember(Name = "cowl2")] public double Cowl2 { get; set; }

        [DataMember(Name = "apMaster")] public int ApMaster { get; set; }
        [DataMember(Name = "apFd")] public int ApFd { get; set; }
        [DataMember(Name = "apAtArm")] public int ApAtArm { get; set; }
        [DataMember(Name = "apHdgLock")] public int ApHdgLock { get; set; }
        [DataMember(Name = "apHdgBug")] public double ApHdgBug { get; set; }
        [DataMember(Name = "apAltLock")] public int ApAltLock { get; set; }
        [DataMember(Name = "apAltBug")] public double ApAltBug { get; set; }
        [DataMember(Name = "apVsLock")] public int ApVsLock { get; set; }
        [DataMember(Name = "apVsBug")] public double ApVsBug { get; set; }
        [DataMember(Name = "apSpdLock")] public int ApSpdLock { get; set; }
        [DataMember(Name = "apSpdBug")] public double ApSpdBug { get; set; }
        [DataMember(Name = "apMachLock")] public int ApMachLock { get; set; }
        [DataMember(Name = "apMachBug")] public double ApMachBug { get; set; }
        [DataMember(Name = "apNav1")] public int ApNav1 { get; set; }
        [DataMember(Name = "apApr")] public int ApApr { get; set; }
        [DataMember(Name = "apYd")] public int ApYd { get; set; }
        [DataMember(Name = "apLvl")] public int ApLvl { get; set; }

        [DataMember(Name = "com1Act")] public int Com1Act { get; set; }
        [DataMember(Name = "com1Stby")] public int Com1Stby { get; set; }
        [DataMember(Name = "com2Act")] public int Com2Act { get; set; }
        [DataMember(Name = "com2Stby")] public int Com2Stby { get; set; }
        [DataMember(Name = "nav1Act")] public int Nav1Act { get; set; }
        [DataMember(Name = "nav1Stby")] public int Nav1Stby { get; set; }
        [DataMember(Name = "nav2Act")] public int Nav2Act { get; set; }
        [DataMember(Name = "nav2Stby")] public int Nav2Stby { get; set; }
        [DataMember(Name = "obs1")] public double Obs1 { get; set; }
        [DataMember(Name = "obs2")] public double Obs2 { get; set; }
        [DataMember(Name = "xpdr")] public int Xpdr { get; set; }

        [DataMember(Name = "ts")] public long Ts { get; set; }
    }

    [DataContract]
    public class NetMessage
    {
        [DataMember(Name = "type")] public string Type { get; set; }
        [DataMember(Name = "room", EmitDefaultValue = false)] public string Room { get; set; }
        [DataMember(Name = "callsign", EmitDefaultValue = false)] public string Callsign { get; set; }
        [DataMember(Name = "clientKind", EmitDefaultValue = false)] public string ClientKind { get; set; }
        [DataMember(Name = "simConnected", EmitDefaultValue = false)] public bool SimConnected { get; set; }
        [DataMember(Name = "aircraft", EmitDefaultValue = false)] public string Aircraft { get; set; }
        [DataMember(Name = "role", EmitDefaultValue = false)] public string Role { get; set; }
        [DataMember(Name = "command", EmitDefaultValue = false)] public string Command { get; set; }
        [DataMember(Name = "value", EmitDefaultValue = false)] public int Value { get; set; }
        [DataMember(Name = "isFullSync", EmitDefaultValue = false)] public bool IsFullSync { get; set; }
        [DataMember(Name = "snap", EmitDefaultValue = false)] public bool Snap { get; set; }
        [DataMember(Name = "changes", EmitDefaultValue = false)] public List<SysChange> Changes { get; set; }
        [DataMember(Name = "message", EmitDefaultValue = false)] public string Message { get; set; }
        [DataMember(Name = "color", EmitDefaultValue = false)] public string Color { get; set; }
        [DataMember(Name = "duration", EmitDefaultValue = false)] public int Duration { get; set; }
        [DataMember(Name = "activeChaosKeys", EmitDefaultValue = false)] public List<string> ActiveChaosKeys { get; set; }
        [DataMember(Name = "activeTemplate", EmitDefaultValue = false)] public ChecklistTemplateDto ActiveTemplate { get; set; }
        [DataMember(Name = "checkedIds", EmitDefaultValue = false)] public List<string> CheckedIds { get; set; }
        [DataMember(Name = "doneCount", EmitDefaultValue = false)] public int DoneCount { get; set; }
        [DataMember(Name = "totalCount", EmitDefaultValue = false)] public int TotalCount { get; set; }
        [DataMember(Name = "itemId", EmitDefaultValue = false)] public string ItemId { get; set; }
        [DataMember(Name = "state", EmitDefaultValue = false)] public FlightTelemetry State { get; set; }
        [DataMember(Name = "ts", EmitDefaultValue = false)] public long Ts { get; set; }
    }

    public static class JsonCodec
    {
        private static readonly DataContractJsonSerializer Serializer =
            new DataContractJsonSerializer(typeof(NetMessage));

        public static string Serialize(NetMessage msg)
        {
            using (var ms = new MemoryStream())
            {
                Serializer.WriteObject(ms, msg);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static NetMessage Deserialize(string json)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                return (NetMessage)Serializer.ReadObject(ms);
            }
        }
    }
}
