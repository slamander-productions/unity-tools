using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SlamanderProductions.EditorTools
{
    /// <summary>
    /// Right click on a component -> "Replace Component...": swaps the script of the component in the file
    /// that stores it (prefab or scene). The component keeps its file id and all fields with the same name,
    /// so references to it stay. The file is backed up first and restored if anything fails.
    /// </summary>
    public class ReplaceComponentWindow : EditorWindow
    {
        private const string MenuPath = "CONTEXT/MonoBehaviour/Replace Component...";
        private const string BackupFolder = "Library/ReplaceComponentBackups";

        /// <summary>Where the component is really stored.</summary>
        private class Target
        {
            public string path;
            public bool isScene;
            /// <summary>The component inside the file (prefab asset object or scene object).</summary>
            public MonoBehaviour component;
        }

        private class Check
        {
            public readonly List<string> errors = new();
            public readonly List<string> warnings = new();
        }

        private MonoBehaviour clicked;
        private Target target;
        private Type oldType;
        private readonly List<MonoScript> candidates = new();
        private MonoScript selected;
        private Check check;
        private string search = "";
        private Vector2 listScroll;
        private Vector2 checkScroll;


        [MenuItem(MenuPath)]
        private static void Open(MenuCommand command)
        {
            var window = GetWindow<ReplaceComponentWindow>(true, "Replace Component");
            window.minSize = new Vector2(520, 520);
            window.Init((MonoBehaviour)command.context);
        }

        [MenuItem(MenuPath, true)]
        private static bool CanOpen(MenuCommand command)
            => !EditorApplication.isPlayingOrWillChangePlaymode && command.context is MonoBehaviour;


        private void Init(MonoBehaviour component)
        {
            clicked = component;
            target = null;

            // the position in an unsaved prefab may not match the position in the file
            var stage = PrefabStageUtility.GetPrefabStage(component.gameObject);
            if (stage != null && stage.scene.isDirty)
            {
                ShowMessage("Save the open prefab first.");
                return;
            }

            target = Resolve(component);
            oldType = component.GetType();
            selected = null;
            check = null;

            candidates.Clear();
            candidates.AddRange(MonoImporter.GetAllRuntimeMonoScripts()
                .Where(script => script != null && IsCandidate(script.GetClass()))
                .OrderBy(script => Relation(script.GetClass()))
                .ThenBy(script => script.GetClass().Name));
        }


        #region Candidates

        private bool IsCandidate(Type type)
        {
            if (type == null || type == oldType || type.IsAbstract || type.IsGenericType ||
                !typeof(MonoBehaviour).IsAssignableFrom(type))
                return false;
            return CommonBase(oldType, type) != null;
        }

        /// <summary>Like Unity's Add Component list: class name followed by the namespace.</summary>
        private static string DisplayName(Type type)
            => string.IsNullOrEmpty(type.Namespace) ? type.Name : $"{type.Name} ({type.Namespace})";

        /// <summary>Nearest shared class below MonoBehaviour, null when the types are unrelated.</summary>
        private static Type CommonBase(Type a, Type b)
        {
            for (var type = a; type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                if (type.IsAssignableFrom(b))
                    return type;
            return null;
        }

        /// <summary>Sort order: derived, base classes, siblings, further relatives.</summary>
        private int Relation(Type type)
        {
            if (oldType.IsAssignableFrom(type)) return 0;
            if (type.IsAssignableFrom(oldType)) return 1;
            return CommonBase(oldType, type) == oldType.BaseType ? 2 : 3;
        }

        private string RelationText(Type type)
        {
            switch (Relation(type))
            {
                case 0: return "derived";
                case 1: return "base class";
                default: return "shares " + CommonBase(oldType, type).Name;
            }
        }

        #endregion


        private void OnGUI()
        {
            if (target == null || !clicked || !target.component ||EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("Right click a component -> Replace Component...", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField("Component", $"{DisplayName(oldType)}  on {target.component.gameObject.name}");
            EditorGUILayout.LabelField("Stored in", target.path);
            if (!target.isScene)
                EditorGUILayout.HelpBox("This changes the prefab: all its instances and variants get the new component.",
                    MessageType.None);

            search = EditorGUILayout.TextField("Search", search);
            listScroll = EditorGUILayout.BeginScrollView(listScroll, GUILayout.ExpandHeight(true));
            foreach (var script in candidates)
            {
                var type = script.GetClass();
                if (type.FullName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (GUILayout.Toggle(selected == script, $"{DisplayName(type)}  -  {RelationText(type)}",
                        EditorStyles.radioButton) && selected != script)
                {
                    selected = script;
                    check = RunCheck(target, type);
                }
            }
            EditorGUILayout.EndScrollView();

            if (check != null)
            {
                checkScroll = EditorGUILayout.BeginScrollView(checkScroll, GUILayout.Height(160));
                foreach (var error in check.errors)
                    EditorGUILayout.HelpBox(error, MessageType.Error);
                foreach (var warning in check.warnings)
                    EditorGUILayout.HelpBox(warning, MessageType.Warning);
                if (check.errors.Count == 0 && check.warnings.Count == 0)
                    EditorGUILayout.HelpBox("Fits: dependencies, fields and references are fine.", MessageType.Info);
                EditorGUILayout.EndScrollView();
            }

            using (new EditorGUI.DisabledScope(selected == null || check == null || check.errors.Count > 0))
            {
                if (GUILayout.Button("Replace", GUILayout.Height(30)))
                {
                    Replace();
                    GUIUtility.ExitGUI();
                }
            }
        }


        #region Find the file

        private static Target Resolve(MonoBehaviour component)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(component);
            if (source != null)
                return new Target { path = AssetDatabase.GetAssetPath(source), component = source };

            if (EditorUtility.IsPersistent(component))
                return new Target { path = AssetDatabase.GetAssetPath(component), component = component };

            var stage = PrefabStageUtility.GetPrefabStage(component.gameObject);
            if (stage != null)
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(stage.assetPath);
                var inAsset = Find(root.transform, Address(stage.prefabContentsRoot.transform, component));
                return new Target { path = stage.assetPath, component = (MonoBehaviour)inAsset };
            }

            return new Target { path = component.gameObject.scene.path, isScene = true, component = component };
        }

        /// <summary>Sibling indices from the root down to the object, and the index of the component on it.</summary>
        private static (List<int> children, int component) Address(Transform root, Component component)
        {
            var children = new List<int>();
            for (var t = component.transform; t != root; t = t.parent)
                children.Insert(0, t.GetSiblingIndex());
            return (children, Array.IndexOf(component.GetComponents<Component>(), component));
        }

        private static Component Find(Transform root, (List<int> children, int component) address)
        {
            var t = address.children.Aggregate(root, (current, index) => current.GetChild(index));
            return t.GetComponents<Component>()[address.component];
        }

        #endregion


        #region Checks

        private static Check RunCheck(Target target, Type newType)
        {
            var check = new Check();
            var component = target.component;
            var oldType = component.GetType();

            if (string.IsNullOrEmpty(target.path))
                check.errors.Add("The scene has never been saved.");
            else if (!target.path.StartsWith("Assets/"))
                check.errors.Add("The file is not inside Assets/ (package or built-in) and is not changed.");

            CheckDependencies(component, newType, check);
            CheckFields(oldType, newType, check);
            CheckReferences(target, newType, check);
            return check;
        }

        private static void CheckDependencies(MonoBehaviour component, Type newType, Check check)
        {
            var others = component.GetComponents<Component>()
                .Where(other => other != null && other != component)
                .ToList();
            bool Present(Type type) => type.IsAssignableFrom(newType) || others.Any(type.IsInstanceOfType);

            // what the new component needs
            foreach (var required in RequiredTypes(newType))
                if (!Present(required))
                    check.errors.Add($"{newType.Name} requires {required.Name}, which is missing on this object.");

            // what the other components need
            foreach (var other in others)
            foreach (var required in RequiredTypes(other.GetType()))
                if (required.IsInstanceOfType(component) && !Present(required))
                    check.errors.Add($"{other.GetType().Name} requires {required.Name}, " +
                                     $"which {newType.Name} is not.");

            // DisallowMultipleComponent, declared on the new class, one of its bases or an existing component
            foreach (var type in new[] { newType }.Concat(others.Select(other => other.GetType())))
            {
                for (var declaring = type; declaring != null; declaring = declaring.BaseType)
                {
                    if (!declaring.IsDefined(typeof(DisallowMultipleComponent), false) ||
                        !declaring.IsAssignableFrom(newType))
                        continue;
                    foreach (var other in others.Where(declaring.IsInstanceOfType))
                    {
                        var error = $"Only one {declaring.Name} is allowed, there is already {other.GetType().Name}.";
                        if (!check.errors.Contains(error))
                            check.errors.Add(error);
                    }
                }
            }
        }

        private static IEnumerable<Type> RequiredTypes(Type type)
            => type.GetCustomAttributes<RequireComponent>(true)
                .SelectMany(a => new[] { a.m_Type0, a.m_Type1, a.m_Type2 })
                .Where(required => required != null);

        private static void CheckFields(Type oldType, Type newType, Check check)
        {
            var newFields = SerializedFields(newType).ToList();
            var lost = SerializedFields(oldType)
                .Where(old => !newFields.Any(field => field.FieldType == old.FieldType &&
                                                      (field.Name == old.Name || field
                                                          .GetCustomAttributes<UnityEngine.Serialization.FormerlySerializedAsAttribute>()
                                                          .Any(a => a.oldName == old.Name))))
                .Select(old => old.Name)
                .ToList();
            if (lost.Count > 0)
                check.warnings.Add("Values of these fields are lost: " + string.Join(", ", lost));
        }

        private static IEnumerable<FieldInfo> SerializedFields(Type type)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.DeclaredOnly;
            for (; type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                foreach (var field in type.GetFields(flags))
                    if (!field.IsNotSerialized && !field.IsInitOnly &&
                        (field.IsPublic || field.IsDefined(typeof(SerializeField)) ||
                         field.IsDefined(typeof(SerializeReference))))
                        yield return field;
        }

        /// <summary>References that become empty because the field type no longer matches.</summary>
        private static void CheckReferences(Target target, Type newType, Check check)
        {
            var component = target.component;
            if (component.GetType().IsAssignableFrom(newType))
                return; // a derived class fits everywhere the old one did

            var allowed = new HashSet<string> { "Object", "Component", "Behaviour" };
            for (var type = newType; type != null; type = type.BaseType)
                allowed.Add(type.Name);

            var all = target.isScene
                ? component.gameObject.scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Component>(true))
                : component.transform.root.GetComponentsInChildren<Component>(true);

            foreach (var other in all.Where(c => c != null && c != component))
            {
                var property = new SerializedObject(other).GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference ||
                        property.objectReferenceValue != component)
                        continue;

                    var fieldType = Regex.Match(property.type, @"PPtr<\$?(\w+)>").Groups[1].Value;
                    if (!allowed.Contains(fieldType))
                        check.warnings.Add($"{other.gameObject.name}/{other.GetType().Name}.{property.propertyPath} " +
                                           $"({fieldType}) will become empty.");
                    else if (property.propertyPath.EndsWith(".m_Target"))
                    {
                        var method = property.serializedObject.FindProperty(
                            property.propertyPath.Replace(".m_Target", ".m_MethodName"));
                        if (method != null && newType.GetMember(method.stringValue).Length == 0 &&
                            newType.GetMember("set_" + method.stringValue).Length == 0)
                            check.warnings.Add($"Event on {other.gameObject.name}/{other.GetType().Name} calls " +
                                               $"{method.stringValue}, which {newType.Name} does not have.");
                    }
                }
            }

            if (!target.isScene)
                CheckExternalReferences(target, check);
        }

        private static void CheckExternalReferences(Target target, Check check)
        {
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target.component, out string guid, out long id))
                return;
            var reference = $"{{fileID: {id}, guid: {guid},";
            var users = AssetDatabase.GetAllAssetPaths()
                .Where(path => path != target.path && path.StartsWith("Assets/") &&
                               (path.EndsWith(".prefab") || path.EndsWith(".unity") || path.EndsWith(".asset")))
                .Where(path => File.ReadLines(path).Any(line => line.Contains(reference) &&
                                                               !line.Contains("target:") &&
                                                               !line.Contains("m_CorrespondingSourceObject:")))
                .ToList();
            if (users.Count > 0)
                check.warnings.Add("Other files reference this component, check them afterwards:\n" +
                                   string.Join("\n", users));
        }

        #endregion


        #region Replace

        private void Replace()
        {
            var newType = selected.GetClass();
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            var reopenStage = stage != null ? stage.assetPath : null;

            // nothing unsaved may be around, the file is changed on disk and reloaded
            if (stage != null)
            {
                if (stage.scene.isDirty)
                {
                    ShowMessage("Save the open prefab first.");
                    return;
                }
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;
            if (Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Any(scene => scene.isDirty || string.IsNullOrEmpty(scene.path)))
            {
                ShowMessage("All open scenes must be saved first.");
                return;
            }

            // the saving may have changed things, check again
            check = RunCheck(target, newType);
            if (check.errors.Count > 0)
                return;
            if (check.warnings.Count > 0 && !EditorUtility.DisplayDialog("Replace Component",
                    string.Join("\n\n", check.warnings), "Replace anyway", "Cancel"))
                return;

            Directory.CreateDirectory(BackupFolder);
            var backup = $"{BackupFolder}/{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Path.GetFileName(target.path)}";
            File.Copy(target.path, backup);

            try
            {
                if (reopenStage != null)
                    StageUtility.GoToMainStage();

                if (target.isScene)
                    ReplaceInScene(target.component, selected);
                else
                    ReplaceInPrefab(target, selected);

                Debug.Log($"Replaced {oldType.Name} with {newType.Name} in {target.path}. Backup: {backup}");
                Close();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Restore(backup, target);
                ShowMessage($"Replacing failed, {target.path} was restored.\n\n{e.Message}");
                Close();
            }
            finally
            {
                if (reopenStage != null)
                    PrefabStageUtility.OpenPrefab(reopenStage);
            }
        }

        private static void ReplaceInPrefab(Target target, MonoScript script)
        {
            var assetRoot = target.component.transform.root;
            var address = Address(assetRoot, target.component);
            var path = target.path;

            // Edit the asset itself. Loading its contents (LoadPrefabContents) would run Awake of
            // [ExecuteAlways] classes like every Selectable, without the parents they expect.
            var root = assetRoot.gameObject;
            SetScript(Find(root.transform, address), script);
            Verify(Find(root.transform, address), script);
            PrefabUtility.SavePrefabAsset(root, out var success);
            if (!success)
                throw new Exception("Unity could not save the prefab.");

            // load the saved file again
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            var reloaded = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Verify(Find(reloaded.transform, address), script);
        }

        private static void ReplaceInScene(MonoBehaviour component, MonoScript script)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(component);
            var scene = component.gameObject.scene;
            var gameObject = component.gameObject;
            var address = Address(gameObject.transform, component);

            SetScript(component, script);
            Verify(Find(gameObject.transform, address), script);
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
                throw new Exception("Unity could not save the scene.");

            ReloadScenes();
            Verify(GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Component, script);
        }

        private static void SetScript(Component component, MonoScript script)
        {
            var serialized = new SerializedObject(component);
            serialized.FindProperty("m_Script").objectReferenceValue = script;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void Verify(Component component, MonoScript script)
        {
            if (component == null || component.GetType() != script.GetClass())
                throw new Exception($"The component was not loaded as {script.GetClass().Name}.");
        }

        private static void ReloadScenes()
        {
            var setup = EditorSceneManager.GetSceneManagerSetup();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.RestoreSceneManagerSetup(setup);
        }

        private static void Restore(string backup, Target target)
        {
            File.Copy(backup, target.path, true);
            AssetDatabase.ImportAsset(target.path,
                ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            if (target.isScene)
                ReloadScenes();
        }

        private static void ShowMessage(string message)
            => EditorUtility.DisplayDialog("Replace Component", message, "OK");

        #endregion
    }
}
