using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AgentCoordination
{
    /// <summary>
    /// Edits a scene or an asset and saves just it, in one call, without ever saving someone else's unsaved changes.
    /// <see cref="EditorSceneManager.SaveOpenScenes"/> and <see cref="AssetDatabase.SaveAssets"/> save everything open or
    /// changed, other sessions' and the person's half-done work included, and <c>isDirty</c> can't say whose changes a
    /// scene holds. So these refuse a scene (or asset) that already has unsaved changes, unless the caller says they're
    /// its own; make the edits as one undo step; and save only that scene (or asset), straight away.
    /// </summary>
    public static class SceneEdits
    {
        const string k_Marker = "[AgentCoordination]";

        /// <summary>
        /// Runs <paramref name="edits"/> on <paramref name="scene"/> (loaded, and saved before, so it has a file) and saves
        /// that scene alone. Refuses, doing nothing, when the scene has unsaved changes already (unless
        /// <paramref name="areUnsavedChangesYours"/>), in play mode, while scripts compile or a test run holds the
        /// play-mode lock. When <paramref name="edits"/> throws, its undoable changes are undone, nothing is saved and
        /// the exception is in <paramref name="blocker"/>. Changes needn't be recorded with <see cref="Undo"/> to be
        /// saved, but only recorded ones can be undone.
        /// </summary>
        /// <param name="owner">Your session's name, for the undo step and the Console.</param>
        public static bool TryRun(string owner, Scene scene, Action edits, out string blocker, bool areUnsavedChangesYours = false)
        {
            if (!CanEdit(out blocker))
                return false;
            if (!scene.IsValid() || !scene.isLoaded)
            {
                blocker = "the scene isn't loaded";
                return false;
            }
            if (string.IsNullOrEmpty(scene.path))
            {
                blocker = $"'{scene.name}' has never been saved, so it has no file to save to";
                return false;
            }
            if (scene.isDirty && !areUnsavedChangesYours)
            {
                blocker = $"'{scene.path}' already has unsaved changes, which may not be yours: ask the user (or the session that made them) to save or discard them first";
                return false;
            }
            if (!EditClaims.IsFreeFor(owner, new[] { scene.path }, out string claimed))
            {
                blocker = $"'{scene.path}' is {claimed}";
                return false;
            }

            if (!TryRunAsOneStep(owner, $"edit {scene.name}", edits, out blocker))
                return false;
            // Marked changed whatever the edits did, so changes made without Undo are saved too.
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
            {
                blocker = $"'{scene.path}' couldn't be saved (see the Console); it's left with your changes unsaved";
                return false;
            }
            Debug.Log($"{k_Marker} '{owner}' edited and saved {scene.path}.");
            EventLog.Write("scene.saved", owner, scene.path);
            return true;
        }

        /// <summary>
        /// As <see cref="TryRun(string, Scene, Action, out string, bool)"/>, for the scene at
        /// <paramref name="scenePath"/>. A scene that isn't open is opened alongside the open ones for the edit and closed
        /// again after, so the open scenes stay as they were.
        /// </summary>
        public static bool TryRun(string owner, string scenePath, Action<Scene> edits, out string blocker, bool areUnsavedChangesYours = false)
        {
            if (!CanEdit(out blocker))
                return false;
            var scene = SceneManager.GetSceneByPath(scenePath);
            if (scene.IsValid() && scene.isLoaded)
                return TryRun(owner, scene, () => edits(scene), out blocker, areUnsavedChangesYours);

            Scene opened;
            try
            {
                opened = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            }
            catch (ArgumentException e)
            {
                blocker = $"'{scenePath}' couldn't be opened: {e.Message}";
                return false;
            }
            try
            {
                return TryRun(owner, opened, () => edits(opened), out blocker, areUnsavedChangesYours);
            }
            finally
            {
                // Saved by now, or not to be saved: closed without asking.
                if (opened.IsValid())
                    EditorSceneManager.CloseScene(opened, true);
            }
        }

        /// <summary>
        /// Runs <paramref name="edits"/> on <paramref name="asset"/> and saves that asset alone, with the same refusals
        /// as a scene edit. The asset is recorded for undo before <paramref name="edits"/> runs.
        /// </summary>
        public static bool TryRunOnAsset(string owner, Object asset, Action edits, out string blocker, bool areUnsavedChangesYours = false)
        {
            if (!CanEdit(out blocker))
                return false;
            if (asset == null || !EditorUtility.IsPersistent(asset))
            {
                blocker = "that isn't an asset saved in the project";
                return false;
            }
            string path = AssetDatabase.GetAssetPath(asset);
            if (EditorUtility.IsDirty(asset) && !areUnsavedChangesYours)
            {
                blocker = $"'{path}' already has unsaved changes, which may not be yours: ask the user (or the session that made them) first";
                return false;
            }
            if (!EditClaims.IsFreeFor(owner, new[] { path }, out string claimed))
            {
                blocker = $"'{path}' is {claimed}";
                return false;
            }

            if (!TryRunAsOneStep(owner, $"edit {asset.name}", () =>
                {
                    Undo.RecordObject(asset, $"{owner}: edit {asset.name}");
                    edits();
                }, out blocker))
                return false;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            Debug.Log($"{k_Marker} '{owner}' edited and saved {path}.");
            EventLog.Write("asset.saved", owner, path);
            return true;
        }

        static bool CanEdit(out string blocker)
        {
            blocker = null;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                blocker = "play mode is on: scene edits made now are lost when it ends, and scenes can't be saved";
            else if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                blocker = "scripts are compiling or assets importing; try again once that's done";
            else if (PlayModeLock.Current is { IsTestRun: true } holder)
                blocker = $"'{holder.Owner}' is running tests, which open and close scenes; try again when they finish";
            return blocker == null;
        }

        // Runs the edits as one undo step, undoing what it can if they throw.
        static bool TryRunAsOneStep(string owner, string what, Action edits, out string blocker)
        {
            blocker = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName($"{owner}: {what}");
            try
            {
                edits();
            }
            catch (Exception e)
            {
                Undo.RevertAllDownToGroup(group);
                blocker = $"the edit threw, so what could be undone was and nothing was saved: {e.GetType().Name}: {e.Message}";
                Debug.LogException(e);
                return false;
            }
            Undo.CollapseUndoOperations(group);
            return true;
        }
    }
}
