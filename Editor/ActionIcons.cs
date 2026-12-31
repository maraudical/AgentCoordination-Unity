using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    /// <summary>
    /// The icon for what's being done, or waited for, at the left of a block's top bar in the Play Mode Queue window. All are
    /// the Editor's own or, where it has none that fits (its padlock is black on the light skin, say), the package's, each with
    /// a light and a dark picture. Some are drawn off-centre, so each is moved by what it takes to centre the part that shows.
    /// </summary>
    [AutoStaticsCleanup]
    static partial class ActionIcons
    {
        public const string Playing = "PlayButton";
        public const string Tests = "tests";
        public const string Called = "StepButton";
        public const string Paused = "PauseButton";
        const string k_Compiling = "compiling";
        const string k_Recompile = "recompile";
        const string k_Lock = "lock";

        // The package's own, <name>-light.png and <name>-dark.png, in the greys of the Editor's icons.
        static string IconFolder => PlayModeLock.EditorFolder + "/Icons/Actions";

        // Anything fainter than this is a soft edge or a shadow, not part of the shape.
        const byte k_VisibleAlpha = 40;

        // How far each icon's shape is from the middle of its picture, as a fraction of its size (right and down are positive).
        static readonly Dictionary<string, Vector2> k_OffCentre = new();

        /// <summary>The icon of a session's action that goes ahead of the line.</summary>
        public static string Of(PlayModeLock.WaitReason reason) => reason switch
        {
            PlayModeLock.WaitReason.UnsavedScene => "SaveAs",
            PlayModeLock.WaitReason.Compiling => k_Compiling,
            PlayModeLock.WaitReason.Editing => "CustomTool",
            PlayModeLock.WaitReason.Importing => "Import",
            PlayModeLock.WaitReason.CompileErrors => "console.erroricon.sml",
            PlayModeLock.WaitReason.RunningTests => Tests,
            _ => k_Lock
        };

        /// <summary>The icon of what an entry in line waits to do.</summary>
        public static string Of(TurnKind kind) => kind switch
        {
            TurnKind.Run => Playing,
            TurnKind.Tests => Tests,
            TurnKind.Refresh => k_Recompile,
            TurnKind.Pause => Paused,
            _ => k_Lock
        };

        /// <summary>Shows the icon in an image, centred by its visible part.</summary>
        public static void Show(Image image, string name)
        {
            var texture = Find(name);
            if (image.image == texture)
                return;
            image.image = texture;
            var offset = OffCentreOf(name, texture);
            image.style.translate = new Translate(Length.Percent(-offset.x * 100f), Length.Percent(-offset.y * 100f));
            // The tests checklist fills more of its picture than the others do, so it's drawn a touch smaller.
            float scale = name == Tests ? k_TestsScale : 1f;
            image.style.scale = new Scale(new Vector2(scale, scale));
        }

        const float k_TestsScale = 0.88f;

        /// <summary>The icon's picture for the current Editor skin.</summary>
        internal static Texture Find(string name) => name is Tests or k_Compiling or k_Recompile or k_Lock
            ? AssetDatabase.LoadAssetAtPath<Texture2D>($"{IconFolder}/{name}-{(EditorGUIUtility.isProSkin ? "dark" : "light")}.png")
            : EditorGUIUtility.IconContent(name).image;

        static Vector2 OffCentreOf(string name, Texture texture)
        {
            if (texture == null)
                return Vector2.zero;
            // The two skins have their own pictures.
            string key = $"{name}|{EditorGUIUtility.isProSkin}";
            if (!k_OffCentre.TryGetValue(key, out var offset))
                k_OffCentre[key] = offset = MeasureOffCentre(PixelsOf(texture), texture.width, texture.height);
            return offset;
        }

        // The Editor's icons can't be read directly, so through a copy on the GPU.
        static Color32[] PixelsOf(Texture texture)
        {
            var target = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var copy = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            copy.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            var pixels = copy.GetPixels32();
            Object.DestroyImmediate(copy);
            return pixels;
        }

        /// <summary>
        /// How far the visible part of a picture is from its middle, as a fraction of its size: right and down are positive.
        /// The pixels run from the bottom left.
        /// </summary>
        internal static Vector2 MeasureOffCentre(Color32[] pixels, int width, int height)
        {
            int left = width, right = -1, bottom = height, top = -1;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (pixels[y * width + x].a < k_VisibleAlpha)
                        continue;
                    left = Mathf.Min(left, x);
                    right = Mathf.Max(right, x);
                    bottom = Mathf.Min(bottom, y);
                    top = Mathf.Max(top, y);
                }
            }
            if (right < 0)
                return Vector2.zero;
            // Drawn to fit a square, so against its longer side.
            float size = Mathf.Max(width, height);
            return new Vector2((left + right + 1 - width) * 0.5f / size, (height - bottom - top - 1) * 0.5f / size);
        }
    }
}
