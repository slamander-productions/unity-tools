using System;
using System.Globalization;
using System.Reflection;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using UnityEngine.Networking;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace SlamanderProductions.EditorTools
{
    /// <summary>
    /// Unity pins a git package to the commit it was installed with. This compares the installed version
    /// with package.json on main, at most once a day, and installs the new one if the user agrees.
    /// Does nothing on start if the package is not installed from git (local or embedded while developing).
    /// </summary>
    [InitializeOnLoad]
    internal static class PackageUpdater
    {
        private const string Title = "Editor Tools";
        private const string Folder = "editor-tools";
        private const string Menu_ = "Tools/" + Title + "/";
        private const string CheckMenu = Menu_ + "Nach Updates suchen";
        private const string AutoMenu = Menu_ + "Beim Start nach Updates suchen";
        private const string VersionUrl =
            "https://raw.githubusercontent.com/slamander-productions/unity-tools/main/" + Folder + "/package.json";
        // stored per project in UserSettings/
        private const string AutoKey = Folder + ".autoCheck";
        private const string LastCheckKey = Folder + ".lastCheck";

        private static bool busy;

        [Serializable]
        private class Manifest
        {
            public string version;
        }

        private static bool AutoCheck
        {
            get => EditorUserSettings.GetConfigValue(AutoKey) != "false";
            set => EditorUserSettings.SetConfigValue(AutoKey, value ? "true" : "false");
        }

        static PackageUpdater()
        {
            if (!Application.isBatchMode)
                EditorApplication.delayCall += CheckOnStart;
        }

        private static void CheckOnStart()
        {
            var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!AutoCheck || EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorUserSettings.GetConfigValue(LastCheckKey) == today || GitPackage() == null)
                return;
            EditorUserSettings.SetConfigValue(LastCheckKey, today);
            Check(false);
        }

        [MenuItem(CheckMenu)]
        private static void CheckNow() => Check(true);

        [MenuItem(AutoMenu)]
        private static void ToggleAuto() => AutoCheck = !AutoCheck;

        [MenuItem(AutoMenu, true)]
        private static bool ToggleAutoState()
        {
            Menu.SetChecked(AutoMenu, AutoCheck);
            return true;
        }

        /// <summary>The installed package if it comes from git and follows main, otherwise null.</summary>
        private static PackageInfo GitPackage()
        {
            var info = PackageInfo.FindForAssembly(Assembly.GetExecutingAssembly());
            if (info == null || info.source != PackageSource.Git)
                return null;
            var revision = info.git?.revision;
            return string.IsNullOrEmpty(revision) || revision == "HEAD" || revision == "main" ? info : null;
        }

        /// <summary>A check on start stays silent unless there is a new version.</summary>
        private static void Check(bool manual)
        {
            if (busy)
                return;
            var info = GitPackage();
            if (info == null)
            {
                if (manual)
                    Show("Updates gibt es nur, wenn das Paket per Git-URL vom Branch main installiert ist.");
                return;
            }

            busy = true;
            var request = UnityWebRequest.Get(VersionUrl);
            request.timeout = 15;
            request.SendWebRequest().completed += _ =>
            {
                busy = false;
                using (request)
                {
                    var latest = request.result == UnityWebRequest.Result.Success
                        ? Parse(request.downloadHandler.text)
                        : null;
                    if (latest == null || !Version.TryParse(info.version, out var installed))
                    {
                        if (manual)
                            Show("Die Prüfung ist fehlgeschlagen. " + request.error);
                    }
                    else if (latest <= installed)
                    {
                        if (manual)
                            Show($"Version {installed} ist aktuell.");
                    }
                    else if (EditorUtility.DisplayDialog(Title,
                                 $"Version {latest} ist verfügbar (installiert: {installed}).",
                                 "Installieren", "Später"))
                    {
                        // packageId is "name@url", adding the same url again fetches the newest commit
                        Install(info.packageId.Substring(info.packageId.IndexOf('@') + 1));
                    }
                }
            };
        }

        private static Version Parse(string json)
        {
            try
            {
                return Version.TryParse(JsonUtility.FromJson<Manifest>(json)?.version, out var version)
                    ? version
                    : null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static void Install(string source)
        {
            busy = true;
            AddRequest request = Client.Add(source);

            void Wait()
            {
                if (!request.IsCompleted)
                    return;
                EditorApplication.update -= Wait;
                busy = false;
                if (request.Status == StatusCode.Success)
                    Debug.Log($"[{Title}] Version {request.Result.version} installiert.");
                else
                    Show("Das Update ist fehlgeschlagen: " + request.Error?.message);
            }

            EditorApplication.update += Wait;
        }

        private static void Show(string message) => EditorUtility.DisplayDialog(Title, message, "OK");
    }
}
