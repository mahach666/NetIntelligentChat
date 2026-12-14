using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>
    /// The models an external program offered the last time it was asked (the Check button or the open model list), kept in the chat's data folder
    /// so the list in the settings is full the next time the window opens, without starting the program again. Nothing secret is stored: only
    /// identifiers and display names. A damaged or missing file is an empty list.
    /// </summary>
    public static class EngineModelCache
    {
        public const string FileName = "engine-models.json";
        private static readonly object Gate = new object();

        public static AcpModelChoice[] Load(ChatPaths paths, string engineId)
        {
            if (paths == null || string.IsNullOrEmpty(engineId))
                return new AcpModelChoice[0];
            lock (Gate)
            {
                try
                {
                    var file = Path.Combine(paths.Root, FileName);
                    if (!File.Exists(file))
                        return new AcpModelChoice[0];
                    var models = JObject.Parse(File.ReadAllText(file))[engineId] as JArray;
                    if (models == null)
                        return new AcpModelChoice[0];
                    return models.OfType<JObject>()
                        .Select(m => new AcpModelChoice { Id = (string)m["id"], Name = (string)m["name"] })
                        .Where(m => !string.IsNullOrWhiteSpace(m.Id))
                        .Select(m => { m.Name = string.IsNullOrWhiteSpace(m.Name) ? m.Id : m.Name; return m; })
                        .ToArray();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Newtonsoft.Json.JsonException || ex is InvalidCastException)
                {
                    return new AcpModelChoice[0];
                }
            }
        }

        /// <summary>Remembers the models of one program (an empty list is not remembered: the program may simply be signed out right now).</summary>
        public static void Save(ChatPaths paths, string engineId, IEnumerable<AcpModelChoice> models)
        {
            var list = (models ?? new AcpModelChoice[0]).Where(m => m != null && !string.IsNullOrWhiteSpace(m.Id)).ToArray();
            if (paths == null || string.IsNullOrEmpty(engineId) || list.Length == 0)
                return;
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(paths.Root);
                    var file = Path.Combine(paths.Root, FileName);
                    JObject all;
                    try
                    {
                        all = File.Exists(file) ? JObject.Parse(File.ReadAllText(file)) : new JObject();
                    }
                    catch (Newtonsoft.Json.JsonException)
                    {
                        all = new JObject();
                    }
                    all[engineId] = new JArray(list.Select(m => new JObject { ["id"] = m.Id, ["name"] = string.IsNullOrWhiteSpace(m.Name) ? m.Id : m.Name }));
                    File.WriteAllText(file, all.ToString(Newtonsoft.Json.Formatting.Indented));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // the list is a convenience: not being able to remember it must not stop the settings window
                }
            }
        }
    }
}
