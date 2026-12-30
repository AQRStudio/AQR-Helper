using System;
using Newtonsoft.Json;

namespace AQRLiteHelper.Bridge
{
    internal static class BridgeJson
    {
        public static bool TryDeserializeOpenLevel(string json, out OpenLevelRequest? request)
        {
            request = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            try
            {
                request = JsonConvert.DeserializeObject<OpenLevelRequest>(json);
                return request != null;
            }
            catch (Exception ex)
            {
                Main.Mod?.Logger.Warning($"无法解析桥接请求：{ex.Message}");
                return false;
            }
        }

        // Called from download worker threads as well as the bridge loop.
        // Unity's JsonUtility.ToJson must only be called on the main thread and
        // crashes the process when progress events are published from workers.
        public static string Serialize<T>(T value)
        {
            return JsonConvert.SerializeObject(value);
        }
    }
}
