using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VRTasks
{
    /// <summary>Writes an event log and a per-trial summary CSV under persistentDataPath/VRTaskLogs.</summary>
    public class TaskLogger
    {
        readonly string m_EventsPath;
        readonly string m_TrialsPath;
        readonly string m_Participant;
        readonly string m_Task;

        public string Folder { get; }

        public TaskLogger(string task, string participant, string trialHeader)
        {
            m_Task = task;
            m_Participant = participant;
            Folder = Path.Combine(Application.persistentDataPath, "VRTaskLogs");
            Directory.CreateDirectory(Folder);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string baseName = $"{task}_{participant}_{stamp}";
            m_EventsPath = Path.Combine(Folder, baseName + "_events.csv");
            m_TrialsPath = Path.Combine(Folder, baseName + "_trials.csv");
            File.WriteAllText(m_EventsPath, "time,participant,task,trial,condition,phase,event,detail\n");
            File.WriteAllText(m_TrialsPath, "participant,task,trial,condition," + trialHeader + "\n");
            Debug.Log($"[VRTasks] Logging to {Folder}");
        }

        public void Event(int trial, string condition, string phase, string ev, string detail = "")
        {
            File.AppendAllText(m_EventsPath,
                $"{Time.time:F3},{m_Participant},{m_Task},{trial},{condition},{phase},{ev},{Esc(detail)}\n");
        }

        public void Trial(int trial, string condition, IEnumerable<string> values)
        {
            File.AppendAllText(m_TrialsPath,
                $"{m_Participant},{m_Task},{trial},{condition},{string.Join(",", values)}\n");
        }

        static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Contains(",") || s.Contains("\"") ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}
