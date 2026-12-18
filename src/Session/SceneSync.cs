using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SeaPower;
using UnityEngine;

namespace SeaPowerTogether.Session
{
    /// <summary>
    /// Turns the running battle into a byte blob the guest can load, and back.
    ///
    /// The host saves the current mission through the game's own save system and
    /// ships the save text plus the mission ini it points at (BaseFile). The guest
    /// rewrites BaseFile to a local path, writes both files, and asks the game to
    /// load the save exactly as if the player had picked it from the menu. That
    /// keeps the guest's world identical without ever touching unit state: the
    /// state stream takes over from the first snapshot.
    /// </summary>
    public static class SceneSync
    {
        private static readonly Regex BaseFileRegex =
            new Regex(@"(?im)^(\s*BaseFile\s*=\s*)(.*)$", RegexOptions.Compiled);

        public const string HostSaveName = "SPT_Host.sav";
        public const string GuestSaveName = "SPT_Guest.sav";
        public const string GuestMissionName = "SPT_Guest_mission.ini";

        public sealed class Payload
        {
            public string MissionFileName = "";
            public string SaveText = "";
            public string MissionText = "";
        }

        /// <summary>Host: snapshot the live battle into a transferable payload.</summary>
        public static Payload Capture()
        {
            if (!Singleton<SceneCreator>.InstanceExists(false))
                throw new InvalidOperationException("No mission is loaded");

            string path = SaveLoadManager.SaveGame(HostSaveName, SaveLoadManager.SaveType.InGame, true, "");
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new InvalidOperationException("SaveGame produced no file");

            string saveText = File.ReadAllText(path);
            string missionPath = ExtractBaseFile(saveText);
            string missionText = "";
            if (!string.IsNullOrEmpty(missionPath) && File.Exists(missionPath))
                missionText = File.ReadAllText(missionPath);
            else
                Plugin.Log.LogWarning("[Scene] mission file not found next to the save: " + missionPath);

            return new Payload
            {
                MissionFileName = string.IsNullOrEmpty(missionPath) ? "" : Path.GetFileName(missionPath),
                SaveText = saveText,
                MissionText = missionText,
            };
        }

        public static byte[] Pack(Payload p)
        {
            var saveBytes = Encoding.UTF8.GetBytes(p.SaveText ?? "");
            var missionBytes = Encoding.UTF8.GetBytes(p.MissionText ?? "");
            var nameBytes = Encoding.UTF8.GetBytes(p.MissionFileName ?? "");

            int total = 4 + nameBytes.Length + 4 + saveBytes.Length + 4 + missionBytes.Length;
            var buffer = new byte[total];
            int o = 0;
            WriteInt(buffer, ref o, nameBytes.Length); Buffer.BlockCopy(nameBytes, 0, buffer, o, nameBytes.Length); o += nameBytes.Length;
            WriteInt(buffer, ref o, saveBytes.Length); Buffer.BlockCopy(saveBytes, 0, buffer, o, saveBytes.Length); o += saveBytes.Length;
            WriteInt(buffer, ref o, missionBytes.Length); Buffer.BlockCopy(missionBytes, 0, buffer, o, missionBytes.Length);
            return buffer;
        }

        public static Payload Unpack(byte[] data)
        {
            int o = 0;
            var name = ReadString(data, ref o);
            var save = ReadString(data, ref o);
            var mission = ReadString(data, ref o);
            return new Payload { MissionFileName = name, SaveText = save, MissionText = mission };
        }

        /// <summary>Guest: write the payload into the local save dir and load it.</summary>
        public static IEnumerator LoadPayload(Payload payload)
        {
            string savesDir = Path.Combine(Application.persistentDataPath, "Saves");
            Directory.CreateDirectory(savesDir);
            string savePath = Path.Combine(savesDir, GuestSaveName);
            string missionPath = Path.Combine(savesDir, GuestMissionName);

            if (!string.IsNullOrEmpty(payload.MissionText))
            {
                File.WriteAllText(missionPath, payload.MissionText);
                payload.SaveText = BaseFileRegex.Replace(payload.SaveText,
                    m => m.Groups[1].Value + missionPath.Replace("\\", "/"));
            }

            File.WriteAllText(savePath, payload.SaveText);
            IniHandler.invalidateCache();
            Globals.OpenMission(savePath);
            Plugin.Log.LogInfo("[Scene] guest loading " + savePath);

            Launch.EnsureGuestLoadRules(savePath);

            var actions = new List<LoadAction>
            {
                new LoadAction(99999, "UnloadOldMission", MissionManager.DoUnload(), 1),
            };
            MissionManager.DoLoad(actions);
            yield break;
        }

        private static string ExtractBaseFile(string saveText)
        {
            var m = BaseFileRegex.Match(saveText ?? "");
            return m.Success ? m.Groups[2].Value.Trim() : "";
        }

        private static void WriteInt(byte[] b, ref int o, int v)
        {
            b[o++] = (byte)v; b[o++] = (byte)(v >> 8); b[o++] = (byte)(v >> 16); b[o++] = (byte)(v >> 24);
        }

        private static string ReadString(byte[] b, ref int o)
        {
            int len = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
            o += 4;
            if (len <= 0) return "";
            var s = Encoding.UTF8.GetString(b, o, len);
            o += len;
            return s;
        }
    }

    /// <summary>Rules applied to a guest load so the world does not fight the host.</summary>
    public static class Launch
    {
        public static void EnsureGuestLoadRules(string savePath)
        {
            // Guest never simulates the battle, so its save must not be treated as
            // a live game: the load path itself is enough, and the puppet layer
            // freezes simulation once the scene exists.
        }
    }
}
