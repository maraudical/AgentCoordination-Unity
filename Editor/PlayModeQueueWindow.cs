using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    /// <summary>
    /// Window &gt; AI &gt; Play Mode Queue: who has play mode now (an agent's run, a test run, a person playing, or someone
    /// called to take their turn) and who is waiting, in order, kept up to date; then every session around (its AI, what
    /// it's doing, its edit claims and unread messages: <see cref="AgentPresence"/>). The layout is in PlayModeQueueWindow.uxml
    /// and the styling in PlayModeQueueWindow.uss, beside this script.
    /// </summary>
    public sealed partial class PlayModeQueueWindow : EditorWindow
    {
        const string k_MenuPath = "Window/AI/Play Mode Queue";
        const string k_Title = "Play Mode Queue";
        const long k_RefreshMilliseconds = 500;

        const string k_BlockClass = "play-mode-queue__block";
        const string k_BlockPersonClass = "play-mode-queue__block--person";
        const string k_BlockAgentPlayingClass = "play-mode-queue__block--agent-playing";
        const string k_BlockCalledClass = "play-mode-queue__block--called";
        const string k_BlockFreeClass = "play-mode-queue__block--free";
        const string k_BlockDraggableClass = "play-mode-queue__block--draggable";
        const string k_BlockDraggingClass = "play-mode-queue__block--dragging";
        const string k_DropIndicatorClass = "play-mode-queue__drop-indicator";
        // How far the pointer moves with the button down before a press becomes a drag.
        const float k_DragThreshold = 4f;

        VisualElement m_Line;
        Label m_LineEmpty;
        HelpBox m_Notice;
        Label m_LineHeader;
        BlockView m_NowBlock;
        readonly List<BlockView> m_LineBlocks = new();

        // Dragging a waiting block to another place in line.
        BlockView m_Pressed;
        Vector2 m_PressStart;
        bool m_IsDragging;
        int m_DropIndex = -1;
        VisualElement m_DropIndicator;

        /// <summary>Opens the window, or brings it to the front.</summary>
        [MenuItem(k_MenuPath)]
        public static void Open()
        {
            var window = GetWindow<PlayModeQueueWindow>();
            window.titleContent = new GUIContent(k_Title, EditorGUIUtility.IconContent("d_PlayButton").image);
            window.Show();
        }

        void CreateGUI()
        {
            string folder = PlayModeLock.EditorFolder;
            AssetDatabase.LoadAssetAtPath<VisualTreeAsset>($"{folder}/PlayModeQueueWindow.uxml").CloneTree(rootVisualElement);
            rootVisualElement.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>($"{folder}/PlayModeQueueWindow.uss"));

            m_Line = rootVisualElement.Q("lineContainer");
            m_LineEmpty = rootVisualElement.Q<Label>("lineEmptyLabel");
            m_LineHeader = rootVisualElement.Q<Label>("lineHeader");
            m_Notice = rootVisualElement.Q<HelpBox>("noticeHelpBox");
            m_NowBlock = new BlockView();
            rootVisualElement.Q("nowContainer").Add(m_NowBlock.Root);
            m_LineBlocks.Clear();
            m_DropIndicator = new VisualElement { pickingMode = PickingMode.Ignore };
            m_DropIndicator.AddToClassList(k_DropIndicatorClass);
            m_DropIndicator.style.display = DisplayStyle.None;
            m_Line.Add(m_DropIndicator);

            Refresh();
            rootVisualElement.schedule.Execute(Refresh).Every(k_RefreshMilliseconds);
            CreateSessionsGUI();
        }

        // Read from the lock's file each time. The blocks stay: only what changed in them is set (a time, a name), so they
        // aren't rebuilt twice a second and can be picked in the UI Toolkit Debugger. A block is added or taken away only
        // when the line grows or shrinks.
        void Refresh()
        {
            var holder = PlayModeLock.Current;
            var queue = PlayModeLock.Queue;
            bool hasUnsaved = PlayModeLock.HasUnsavedScenes(out string unsaved);

            m_NowBlock.Show(NowBlock(holder));

            // A drag is called off when the line changes under it (someone joins, leaves or is called).
            if (m_Pressed != null && (queue.Count != m_LineBlocks.Count || !HasOwner(queue, m_Pressed.Owner)))
                EndDrag(isDropped: false);

            while (m_LineBlocks.Count < queue.Count)
            {
                var block = new BlockView();
                block.Root.AddToClassList(k_BlockDraggableClass);
                block.Root.tooltip = "Drag to change the order of the line.";
                block.Root.RegisterCallback<PointerDownEvent>(e => OnPointerDown(block, e));
                block.Root.RegisterCallback<PointerMoveEvent>(OnPointerMove);
                block.Root.RegisterCallback<PointerUpEvent>(OnPointerUp);
                block.Root.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag(isDropped: false));
                m_LineBlocks.Add(block);
                m_Line.Add(block.Root);
            }
            while (m_LineBlocks.Count > queue.Count)
            {
                m_LineBlocks[^1].Root.RemoveFromHierarchy();
                m_LineBlocks.RemoveAt(m_LineBlocks.Count - 1);
            }
            for (int i = 0; i < queue.Count; i++)
            {
                m_LineBlocks[i].Owner = queue[i].Owner;
                m_LineBlocks[i].Show(WaiterBlock(i + 1, queue[i]));
            }
            m_DropIndicator.BringToFront();

            SetText(m_LineHeader, queue.Count == 0 ? "In Line" : $"In Line ({queue.Count})");
            SetShown(m_LineEmpty, queue.Count == 0);

            string notice = Notice(holder, queue.Count, hasUnsaved, unsaved) ?? string.Empty;
            if (m_Notice.text != notice)
                m_Notice.text = notice;
            SetShown(m_Notice, notice.Length > 0);
        }

        static bool HasOwner(IReadOnlyList<PlayModeLock.Waiter> queue, string owner)
        {
            foreach (var waiter in queue)
            {
                if (waiter.Owner == owner)
                    return true;
            }
            return false;
        }

        void OnPointerDown(BlockView block, PointerDownEvent e)
        {
            if (e.button != 0 || m_Pressed != null)
                return;
            m_Pressed = block;
            m_PressStart = e.position;
            block.Root.CapturePointer(e.pointerId);
            e.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent e)
        {
            if (m_Pressed == null || !m_Pressed.Root.HasPointerCapture(e.pointerId))
                return;
            if (!m_IsDragging)
            {
                if (Vector2.Distance(e.position, m_PressStart) < k_DragThreshold)
                    return;
                m_IsDragging = true;
                m_Pressed.Root.AddToClassList(k_BlockDraggingClass);
            }
            ShowDropAt(e.position.y);
            e.StopPropagation();
        }

        void OnPointerUp(PointerUpEvent e)
        {
            if (m_Pressed == null || !m_Pressed.Root.HasPointerCapture(e.pointerId))
                return;
            e.StopPropagation();
            EndDrag(isDropped: m_IsDragging);
        }

        // Where the block would go: before the first other block whose middle is below the pointer, or last. The line
        // between blocks shows it.
        void ShowDropAt(float pointerY)
        {
            var others = m_LineBlocks.FindAll(b => b != m_Pressed);
            m_DropIndex = others.FindIndex(b => pointerY < b.Root.worldBound.center.y);
            if (m_DropIndex < 0)
                m_DropIndex = others.Count;
            if (others.Count == 0)
            {
                m_DropIndicator.style.display = DisplayStyle.None;
                return;
            }
            const float gap = 3f;
            float worldY = m_DropIndex < others.Count ? others[m_DropIndex].Root.worldBound.yMin - gap
                : others[^1].Root.worldBound.yMax + gap;
            m_DropIndicator.style.top = m_Line.WorldToLocal(new Vector2(0f, worldY)).y - 1f;
            m_DropIndicator.style.display = DisplayStyle.Flex;
            m_DropIndicator.BringToFront();
        }

        void EndDrag(bool isDropped)
        {
            var pressed = m_Pressed;
            int dropIndex = m_DropIndex;
            m_Pressed = null;
            m_IsDragging = false;
            m_DropIndex = -1;
            m_DropIndicator.style.display = DisplayStyle.None;
            if (pressed == null)
                return;
            pressed.Root.RemoveFromClassList(k_BlockDraggingClass);
            // Let go of the pointer before anything else: letting go raises PointerCaptureOutEvent, which comes back here
            // with nothing pressed.
            foreach (int pointerId in new[] { PointerId.mousePointerId, PointerId.touchPointerIdBase, PointerId.penPointerIdBase })
            {
                if (pressed.Root.HasPointerCapture(pointerId))
                    pressed.Root.ReleasePointer(pointerId);
            }
            if (!isDropped || dropIndex < 0)
                return;
            int from = m_LineBlocks.IndexOf(pressed);
            if (from >= 0 && dropIndex != from)
                PlayModeLock.MoveInQueue(pressed.Owner, dropIndex + 1);
            Refresh();
        }

        static Block NowBlock(PlayModeLock.Holder holder)
        {
            if (holder == null)
            {
                return new Block(null, null, null, "Free",
                    EditorApplication.isPlaying ? "Play mode is on without the lock." : "Nobody is using play mode.", k_BlockFreeClass);
            }

            var now = DateTime.UtcNow;
            string held = Duration(now - holder.Acquired);
            string left = Duration(holder.Expires - now);
            if (holder.IsByHand)
            {
                return new Block(new Stat("Playing", held), new Stat("Ends", "\u221E"),
                    EditorGUIUtility.IconContent("d_PlayButton").image, "A person is playing",
                    "Play was pressed in the Editor. Waiting until it has ended.", k_BlockPersonClass);
            }

            var agent = PlayModeLock.AgentOf(holder.Owner);
            if (holder.IsReserved)
            {
                return new Block(new Stat("Called", held), new Stat("Take within", left), PlayModeLock.IconOf(agent),
                    Title(agent, holder.Owner), holder.Purpose, k_BlockCalledClass);
            }

            bool isPlaying = !holder.IsTestRun && EditorApplication.isPlaying;
            string doing = holder.IsTestRun ? "Running tests" : isPlaying ? "Playing" : "Holding";
            return new Block(new Stat(doing, held), new Stat("Ends in", left), PlayModeLock.IconOf(agent), Title(agent, holder.Owner),
                holder.Purpose, isPlaying ? k_BlockAgentPlayingClass : null);
        }

        static Block WaiterBlock(int place, PlayModeLock.Waiter waiter)
        {
            var agent = PlayModeLock.AgentOf(waiter.Owner);
            var waited = DateTime.UtcNow - new DateTime(waiter.QueuedUtcTicks, DateTimeKind.Utc);
            return new Block(new Stat("In Queue", $"{place}"), new Stat("Waiting", Duration(waited)), PlayModeLock.IconOf(agent),
                Title(agent, waiter.Owner), waiter.Purpose, null);
        }

        // What's holding the line up, when something is.
        static string Notice(PlayModeLock.Holder holder, int waiting, bool hasUnsaved, string unsaved)
        {
            if (hasUnsaved && (waiting > 0 || holder is { IsReserved: true }))
                return $"Nothing can start while a scene has unsaved changes ({unsaved}): Unity would stop on its \"Scene(s) Have Been Modified\" dialog. The next run starts by itself once they're saved.";
            if (holder is { IsByHand: true } && waiting > 0)
                return "The line is waiting for the person playing to stop. The next run starts by itself when they do.";
            return null;
        }

        static string Title(PlayModeLock.Agent agent, string owner) => $"{agent.Name} - {owner}";

        // Sets a label's text (and its tooltip to match) only when it changes.
        static void SetText(Label label, string text, bool hasTooltip = false)
        {
            if (label.text != text)
                label.text = text;
            if (hasTooltip && label.tooltip != text)
                label.tooltip = text;
        }

        static void SetShown(VisualElement element, bool isShown)
        {
            var display = new StyleEnum<DisplayStyle>(isShown ? DisplayStyle.Flex : DisplayStyle.None);
            if (element.style.display != display)
                element.style.display = display;
        }

        // One half of a block's top bar: what it is on the left, its number on the right, so a changing number never moves
        // the words.
        readonly struct Stat
        {
            public readonly string Name;
            public readonly string Value;

            public Stat(string name, string value)
            {
                Name = name;
                Value = value;
            }
        }

        // What one block shows: a top bar of two stats (none when there are none), the icon, the title, the purpose, and
        // the modifier class that colours it (or none).
        readonly struct Block
        {
            public readonly Stat? First;
            public readonly Stat? Second;
            public readonly Texture Icon;
            public readonly string Title;
            public readonly string Purpose;
            public readonly string Modifier;

            public Block(Stat? first, Stat? second, Texture icon, string title, string purpose, string modifier)
            {
                First = first;
                Second = second;
                Icon = icon;
                Title = title;
                Purpose = purpose;
                Modifier = modifier;
            }
        }

        // A block's elements, built once and kept: a top bar of two stats split by a line, then the icon, the title and
        // the purpose. Show sets only what differs from what it shows already.
        sealed class BlockView
        {
            static readonly string[] k_Modifiers = { k_BlockPersonClass, k_BlockAgentPlayingClass, k_BlockCalledClass, k_BlockFreeClass };

            public readonly VisualElement Root = new();
            /// <summary>Whose block it is in the line (null for the block on top).</summary>
            public string Owner;
            readonly VisualElement m_Header = new();
            readonly Label m_FirstName = new();
            readonly Label m_FirstValue = new();
            readonly Label m_SecondName = new();
            readonly Label m_SecondValue = new();
            readonly Image m_Icon = new();
            readonly Label m_Title = new();
            readonly Label m_Purpose = new();

            public BlockView()
            {
                Root.AddToClassList(k_BlockClass);

                m_Header.AddToClassList("play-mode-queue__header");
                m_Header.Add(StatElement(m_FirstName, m_FirstValue));
                var divider = new VisualElement();
                divider.AddToClassList("play-mode-queue__divider");
                m_Header.Add(divider);
                m_Header.Add(StatElement(m_SecondName, m_SecondValue));
                Root.Add(m_Header);

                var body = new VisualElement();
                body.AddToClassList("play-mode-queue__body");
                m_Icon.AddToClassList("play-mode-queue__icon");
                body.Add(m_Icon);
                var text = new VisualElement();
                text.AddToClassList("play-mode-queue__text");
                m_Title.AddToClassList("play-mode-queue__title");
                text.Add(m_Title);
                m_Purpose.AddToClassList("play-mode-queue__purpose");
                text.Add(m_Purpose);
                body.Add(text);
                Root.Add(body);
            }

            public void Show(Block block)
            {
                foreach (string modifier in k_Modifiers)
                {
                    bool isOn = modifier == block.Modifier;
                    if (Root.ClassListContains(modifier) != isOn)
                        Root.EnableInClassList(modifier, isOn);
                }

                bool hasStats = block.First.HasValue && block.Second.HasValue;
                SetShown(m_Header, hasStats);
                if (hasStats)
                {
                    SetText(m_FirstName, block.First.Value.Name);
                    SetText(m_FirstValue, block.First.Value.Value);
                    SetText(m_SecondName, block.Second.Value.Name);
                    SetText(m_SecondValue, block.Second.Value.Value);
                }

                if (m_Icon.image != block.Icon)
                    m_Icon.image = block.Icon;
                SetShown(m_Icon, block.Icon != null);

                SetText(m_Title, block.Title, hasTooltip: true);
                string purpose = string.IsNullOrWhiteSpace(block.Purpose) ? string.Empty : block.Purpose.Trim();
                SetText(m_Purpose, purpose, hasTooltip: true);
                SetShown(m_Purpose, purpose.Length > 0);
            }

            static VisualElement StatElement(Label name, Label value)
            {
                var element = new VisualElement();
                element.AddToClassList("play-mode-queue__stat");
                name.AddToClassList("play-mode-queue__stat-name");
                element.Add(name);
                value.AddToClassList("play-mode-queue__stat-value");
                element.Add(value);
                return element;
            }
        }

        // 0:45, 12:05, 1:02:10.
        static string Duration(TimeSpan span)
        {
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;
            return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes}:{span.Seconds:00}";
        }
    }
}
