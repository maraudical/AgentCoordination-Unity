using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    /// <summary>
    /// Window &gt; AI &gt; Play Mode Queue: who has play mode now (an agent's run, a test run, a person playing, or someone
    /// called to take their turn), or the session that goes ahead of the line because it's compiling, editing, saving and so
    /// on, and who is waiting, in order, kept up to date. The layout is in PlayModeQueueWindow.uxml and the styling in PlayModeQueueWindow.uss, beside this script.
    /// </summary>
    public sealed class PlayModeQueueWindow : EditorWindow, IHasCustomMenu
    {
        const string k_MenuPath = "Window/AI/Play Mode Queue";
        const string k_Title = "Play Mode Queue";
        const long k_RefreshMilliseconds = 500;
        // In place of a time for something that lasts until somebody ends it: infinity.
        const string k_NoLimit = "\u221E";
        const string k_DragTooltip = "Drag to change its priority: P0 at the top of the line, P4 at the bottom, or what's between the two you drop it between.";

        const string k_BlockClass = "play-mode-queue__block";
        const string k_BlockPersonClass = "play-mode-queue__block--person";
        const string k_BlockAgentPlayingClass = "play-mode-queue__block--agent-playing";
        const string k_BlockCalledClass = "play-mode-queue__block--called";
        const string k_BlockWaitingClass = "play-mode-queue__block--waiting";
        const string k_BlockFreeClass = "play-mode-queue__block--free";
        const string k_BlockPausedClass = "play-mode-queue__block--paused";
        const string k_BlockPauseClass = "play-mode-queue__block--pause";
        const string k_BlockDraggableClass = "play-mode-queue__block--draggable";
        const string k_BlockDraggingClass = "play-mode-queue__block--dragging";
        const string k_DropIndicatorClass = "play-mode-queue__drop-indicator";
        const string k_MenuButtonClass = "play-mode-queue__menu-button";
        const string k_MenuButtonTooltip = "More";
        // The menu button's three dots as text, drawn larger (the font's own is much smaller than the button's icon) and
        // moved down to sit level with the words around it.
        const string k_MenuGlyph = "<voffset=-0.15em><size=160%><b>\u22EE</b></size></voffset>";

        // The person's actions, worded the same in the window's menu and on the block on top.
        const string k_PlayNextItem = "Play next";
        const string k_TakeOverItem = "Take over";
        const string k_StopItem = "Stop";
        const string k_StopAndClearItem = "Stop and Clear Queue";
        const string k_PauseNextItem = "Pause Next";
        const string k_PauseAfterItem = "Pause After";
        const string k_UnpauseItem = "Unpause";
        // How far the pointer moves with the button down before a press becomes a drag.
        const float k_DragThreshold = 4f;

        VisualElement m_Line;
        Label m_LineEmpty;
        HelpBox m_Notice;
        Label m_LineHeader;
        BlockView m_NowBlock;
        // True while the block on top shows the spinner rather than an AI's icon.
        bool m_IsSpinnerShown;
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
            m_NowBlock.MenuClicked = ShowNowMenu;
            rootVisualElement.Q("nowContainer").Add(m_NowBlock.Root);
            m_LineBlocks.Clear();
            m_DropIndicator = new VisualElement { pickingMode = PickingMode.Ignore };
            m_DropIndicator.AddToClassList(k_DropIndicatorClass);
            m_DropIndicator.style.display = DisplayStyle.None;
            m_Line.Add(m_DropIndicator);

            Refresh();
            rootVisualElement.schedule.Execute(Refresh).Every(k_RefreshMilliseconds);
            rootVisualElement.schedule.Execute(Spin).Every(PlayModeLock.SpinnerMilliseconds);
        }

        // Read from the lock's file each time. The blocks stay: only what changed in them is set (a time, a name), so they
        // aren't rebuilt twice a second and can be picked in the UI Toolkit Debugger. A block is added or taken away only
        // when the line grows or shrinks.
        void Refresh()
        {
            var holder = PlayModeLock.Current;
            var queue = PlayModeLock.Queue;
            var wait = PlayModeLock.CurrentWait;
            var pausedSince = PlayModeLock.PausedSinceUtc;
            m_IsSpinnerShown = pausedSince == null && wait is { Owner: null };

            var rows = LineRow.Build(holder, queue, wait);
            // Tests are a turn like any other, so they keep their own block even while a held Play waits on them.
            bool isActionShown = wait != null && wait.Reason != PlayModeLock.WaitReason.RunningTests;
            // Paused, the pause is what everyone waits on, whatever else is going (the person playing, say).
            m_NowBlock.Show(pausedSince is { } since ? PausedBlock(since) : isActionShown ? ActionBlock(wait, holder) : NowBlock(holder));

            // A drag is called off when the line changes under it (someone joins, leaves or is called).
            if (m_Pressed != null && (rows.Count != m_LineBlocks.Count || !rows.Exists(r => r.Waiter.Is(m_Pressed.Row.Owner, m_Pressed.Row.Purpose) && !r.IsCalled)))
                EndDrag(isDropped: false);

            while (m_LineBlocks.Count < rows.Count)
            {
                var block = new BlockView();
                block.MenuClicked = anchor => ShowRowMenu(block, anchor);
                block.Root.RegisterCallback<PointerDownEvent>(e => OnPointerDown(block, e));
                block.Root.RegisterCallback<PointerMoveEvent>(OnPointerMove);
                block.Root.RegisterCallback<PointerUpEvent>(OnPointerUp);
                block.Root.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag(isDropped: false));
                m_LineBlocks.Add(block);
                m_Line.Add(block.Root);
            }
            while (m_LineBlocks.Count > rows.Count)
            {
                m_LineBlocks[^1].Root.RemoveFromHierarchy();
                m_LineBlocks.RemoveAt(m_LineBlocks.Count - 1);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                var block = m_LineBlocks[i];
                block.Row = rows[i];
                block.Show(RowBlock(rows[i]));
                bool isDraggable = !rows[i].IsCalled;
                if (block.Root.ClassListContains(k_BlockDraggableClass) != isDraggable)
                {
                    block.Root.EnableInClassList(k_BlockDraggableClass, isDraggable);
                    block.Root.tooltip = isDraggable ? k_DragTooltip : string.Empty;
                }
            }
            m_DropIndicator.BringToFront();

            SetText(m_LineHeader, rows.Count == 0 ? "In Line" : $"In Line ({rows.Count})");
            SetShown(m_LineEmpty, rows.Count == 0);

            string notice = Notice(holder, rows.Count, pausedSince != null) ?? string.Empty;
            if (m_Notice.text != notice)
                m_Notice.text = notice;
            SetShown(m_Notice, notice.Length > 0);
        }

        void Spin()
        {
            if (m_IsSpinnerShown)
                m_NowBlock.SetIcon(PlayModeLock.SpinnerIcon);
        }

        void OnPointerDown(BlockView block, PointerDownEvent e)
        {
            if (e.button != 0 || m_Pressed != null || block.Row is not { IsCalled: false })
                return;
            // A press on the block's menu button opens the menu; it doesn't start a drag.
            if (e.target is VisualElement target && target.ClassListContains(k_MenuButtonClass))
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
            // Nobody goes ahead of a session that's been called already.
            if (m_DropIndex == 0 && others.Count > 0 && others[0].Row.IsCalled)
                m_DropIndex = 1;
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
            PlaceAt(pressed, dropIndex);
        }

        // Puts a block's entry at dropIndex among the other blocks (0: first, never ahead of a session called already),
        // with the priority between its new neighbours, as a person placing it: dropped or moved where it was, it stays put.
        void PlaceAt(BlockView block, int dropIndex)
        {
            var others = m_LineBlocks.FindAll(b => b != block);
            dropIndex = Mathf.Clamp(dropIndex, FirstPlaceFor(block), others.Count);
            if (dropIndex != m_LineBlocks.IndexOf(block))
            {
                var above = dropIndex > 0 ? others[dropIndex - 1].Row : null;
                var below = dropIndex < others.Count ? others[dropIndex].Row : null;
                PlayModeLock.PlaceByPerson(block.Row.Waiter, LineRow.PriorityBetween(above, below), below?.Waiter);
            }
            Refresh();
        }

        // The first place a block can move to: behind a session that's been called already, if there is one.
        int FirstPlaceFor(BlockView block) =>
            m_LineBlocks.Count > 0 && m_LineBlocks[0] != block && m_LineBlocks[0].Row.IsCalled ? 1 : 0;

        // The window's own menu (its tab's three dots).
        public void AddItemsToMenu(GenericMenu menu)
        {
            AddNowItems(menu);
            menu.AddSeparator(string.Empty);
            // Pause Next pauses the line once whatever is going now ends (at once when nothing is); checked, it's taken out.
            if (PlayModeLock.IsPaused)
                AddItem(menu, k_UnpauseItem, true, false, PlayModeLock.UnpauseByPerson);
            else
                AddItem(menu, k_PauseNextItem, true, PlayModeLock.IsPauseNextQueued, () => PlayModeLock.TogglePauseAfterByPerson());
            menu.AddSeparator(string.Empty);
            AddItem(menu, k_StopAndClearItem, PlayModeLock.CanStopAndClear, false, () => PlayModeLock.StopAndClearByPerson(isConfirmed: false));
        }

        // What can be done about whatever is going now; Stop asks first when it would stop an agent.
        void AddNowItems(GenericMenu menu)
        {
            AddItem(menu, k_PlayNextItem, PlayModeLock.CanPlayNext, PlayModeLock.IsPlayNextQueued, PlayModeLock.TogglePlayNextByPerson);
            AddItem(menu, k_TakeOverItem, PlayModeLock.CanTakeOverRun, false, PlayModeLock.TakeOverRunByPerson);
            AddItem(menu, k_StopItem, PlayModeLock.CanStop, false, () => PlayModeLock.StopByPerson(isConfirmed: false));
        }

        void AddItem(GenericMenu menu, string name, bool isEnabled, bool isChecked, Action action)
        {
            if (isEnabled)
                menu.AddItem(new GUIContent(name), isChecked, () => { action(); Refresh(); });
            else
                menu.AddDisabledItem(new GUIContent(name), isChecked);
        }

        // The block on top: the same actions on whatever is going now, in Unity's own menu like the window's.
        void ShowNowMenu(VisualElement anchor)
        {
            var menu = new GenericMenu();
            if (PlayModeLock.IsPaused)
            {
                // The pause on top has one thing to do.
                AddItem(menu, k_UnpauseItem, true, false, PlayModeLock.UnpauseByPerson);
            }
            else
            {
                AddNowItems(menu);
                menu.AddSeparator(string.Empty);
                AddItem(menu, k_PauseAfterItem, true, PlayModeLock.IsPauseNextQueued, () => PlayModeLock.TogglePauseAfterByPerson());
            }
            menu.DropDown(anchor.worldBound);
        }

        // A block in line: move it, or take it out of the line.
        void ShowRowMenu(BlockView block, VisualElement anchor)
        {
            if (block.Row is not { } row)
                return;
            int index = m_LineBlocks.IndexOf(block);
            int last = m_LineBlocks.Count - 1;
            bool canMoveUp = !row.IsCalled && index > FirstPlaceFor(block);
            bool canMoveDown = !row.IsCalled && index < last;
            var menu = new GenericMenu();
            AddItem(menu, row.IsPause ? "Move to front" : "Play next (move to front)", canMoveUp, false, () => PlaceAt(block, 0));
            AddItem(menu, "Move up", canMoveUp, false, () => PlaceAt(block, index - 1));
            AddItem(menu, "Move down", canMoveDown, false, () => PlaceAt(block, index + 1));
            AddItem(menu, row.IsPause ? "Move to back" : "Play last (move to back)", canMoveDown, false, () => PlaceAt(block, last));
            menu.AddSeparator(string.Empty);
            if (row.IsPause)
            {
                AddItem(menu, "Remove pause", true, false, () => PlayModeLock.RemovePauseByPerson(row.Waiter));
            }
            else
            {
                // A pause right behind it, with its priority; checked when there's one there already, which it takes out.
                AddItem(menu, k_PauseAfterItem, true, PlayModeLock.IsPausedAfter(row.Waiter),
                    () => PlayModeLock.TogglePauseAfterByPerson(row.Waiter));
                menu.AddSeparator(string.Empty);
                AddItem(menu, "Remove from line", true, false, () => PlayModeLock.RemoveByPerson(row.Waiter, row.IsCalled));
            }
            menu.DropDown(anchor.worldBound);
        }

        // A session that goes ahead of the line for something other than playing or testing: what it's doing and for how
        // long, when that ends at the latest (or, for a compile, how long the last one took), then the session and its
        // purpose as ever (a refresh's own, once it has started). With no purpose given, or no session known, the reason
        // stands in.
        static Block ActionBlock(PlayModeLock.Wait wait, PlayModeLock.Holder holder)
        {
            var now = DateTime.UtcNow;
            var action = new Stat(wait.Action, Duration(now - PlayModeLock.WaitingSince), ActionIcons.Of(wait.Reason));
            var limit = wait.IsLoadingScripts
                ? new Stat("Last took", SharedRefresh.LastCompileTook is { } took ? Duration(took) : "-")
                : new Stat("Ends in", wait.EndsUtc is { } ends ? Duration(ends - now) : k_NoLimit);
            if (wait.Owner == null)
                return new Block(action, limit, PlayModeLock.SpinnerIcon, wait.Title, wait.Detail, k_BlockWaitingClass);
            // Only what's being done: the refresh's own purpose, or the holder's; never one of its entries still in line.
            string purpose = wait.IsLoadingScripts ? SharedRefresh.RefreshingPurpose : holder?.Owner == wait.Owner ? holder.Purpose : null;
            return new Block(action, limit, IconOf(wait.Owner), Title(wait.Owner) + wait.More,
                string.IsNullOrWhiteSpace(purpose) ? wait.Detail : purpose, k_BlockWaitingClass);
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
                return new Block(new Stat("Playing", held, ActionIcons.Playing), new Stat("Ends in", k_NoLimit),
                    PlayModeLock.PersonIcon, "A person is playing",
                    "Play was pressed in the Editor. Waiting until it has ended.", k_BlockPersonClass);
            }

            if (holder.IsReserved)
            {
                return new Block(new Stat("Called", held, ActionIcons.Called), new Stat("Take within", left), IconOf(holder.Owner),
                    Title(holder.Owner), holder.Purpose, k_BlockCalledClass);
            }

            // Blue whenever play mode is on under this holder, a play-mode test run's included; edit-mode tests stay grey.
            bool isPlaying = EditorApplication.isPlaying;
            var doing = holder.IsTestRun ? new Stat("Running tests", held, ActionIcons.Tests)
                : isPlaying ? new Stat("Playing", held, ActionIcons.Playing)
                : new Stat("Holding", held, ActionIcons.Of(PlayModeLock.WaitReason.Holding));
            return new Block(doing, new Stat("Ends in", left), IconOf(holder.Owner), Title(holder.Owner),
                holder.Purpose, isPlaying ? k_BlockAgentPlayingClass : null);
        }

        // The line held at the person's pause: nothing in it starts until they unpause.
        static Block PausedBlock(DateTime sinceUtc)
        {
            return new Block(new Stat("Paused", Duration(DateTime.UtcNow - sinceUtc), ActionIcons.Paused), new Stat("Ends in", k_NoLimit),
                PlayModeLock.PersonIcon, "Paused by user", $"Click the {k_MenuGlyph} menu and select <i>{k_UnpauseItem}</i> to resume.", k_BlockPausedClass);
        }

        static Block RowBlock(LineRow row)
        {
            if (row.IsPause)
            {
                return new Block(new Stat("Priority", $"{row.Waiter.Priority}", ActionIcons.Paused, PriorityTooltip(row.Waiter)),
                    new Stat("Waiting", Duration(DateTime.UtcNow - row.SinceUtc)), ActionIcons.Find(ActionIcons.Paused),
                    "Pause", "The line pauses here until you unpause.", k_BlockPauseClass);
            }
            return new Block(new Stat("Priority", $"{row.Waiter.Priority}", ActionIcons.Of(row.Waiter.Kind), PriorityTooltip(row.Waiter)),
                new Stat(row.IsCalled ? "Called" : "Waiting", Duration(DateTime.UtcNow - row.SinceUtc)),
                IconOf(row.Owner), Title(row.Owner), row.Purpose, null);
        }

        // What the level means, and why this entry has it.
        static string PriorityTooltip(PlayModeLock.Waiter waiter)
        {
            string meaning = waiter.Priority switch
            {
                TurnPriority.P0 => "everyone is blocked",
                TurnPriority.P1 => "the user is waiting on it",
                TurnPriority.P2 => "normal work",
                TurnPriority.P3 => "a long comparison or measurement",
                _ => "whenever there's time"
            };
            string raised = !waiter.IsPriorityByPerson && waiter.Priority < waiter.AskedPriority ? $"\nRaised from {waiter.AskedPriority} while it waited." : string.Empty;
            string reason = waiter.PriorityReason.Length > 0 ? $"\n{waiter.PriorityReason}" : string.Empty;
            return $"{waiter.Priority}: {meaning}.{reason}{raised}";
        }

        // What's holding the line up, when it's a person playing or their pause.
        static string Notice(PlayModeLock.Holder holder, int waiting, bool isPaused)
        {
            if (isPaused)
                return "Nothing in line starts until you unpause (this window's menu, or the block's). You can play and stop as you like meanwhile.";
            if (holder is { IsByHand: true } && waiting > 0)
                return "The line is waiting for the person playing to stop. The next run starts by itself when they do.";
            return null;
        }

        // "<AI> - <session>": the AI it named (by its own name when it has no icon), else "Other AI".
        static string Title(string owner) => $"{PlayModeLock.AgentNameOf(owner)} - {owner}";

        static Texture IconOf(string owner) => PlayModeLock.IconOf(PlayModeLock.AgentOf(owner));

        // Sets a label's text (and its tooltip to match) only when it changes.
        static void SetText(Label label, string text, bool hasTooltip = false)
        {
            if (label.text != text)
                label.text = text;
            // A tooltip shows rich text tags as they are, so it gets the words alone.
            string tooltip = hasTooltip ? System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", string.Empty) : null;
            if (hasTooltip && label.tooltip != tooltip)
                label.tooltip = tooltip;
        }

        static void SetShown(VisualElement element, bool isShown)
        {
            var display = new StyleEnum<DisplayStyle>(isShown ? DisplayStyle.Flex : DisplayStyle.None);
            if (element.style.display != display)
                element.style.display = display;
        }

        // One half of a block's top bar: what it is on the left (after an icon, in the first half), its number on the right,
        // so a changing number never moves the words.
        readonly struct Stat
        {
            public readonly string Name;
            public readonly string Value;
            /// <summary>One of <see cref="ActionIcons"/>, or null for none.</summary>
            public readonly string Icon;
            public readonly string Tooltip;

            public Stat(string name, string value, string icon = null, string tooltip = null)
            {
                Name = name;
                Value = value;
                Icon = icon;
                Tooltip = tooltip ?? string.Empty;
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
            static readonly string[] k_Modifiers = { k_BlockPersonClass, k_BlockAgentPlayingClass, k_BlockCalledClass, k_BlockWaitingClass, k_BlockFreeClass, k_BlockPausedClass, k_BlockPauseClass };

            public readonly VisualElement Root = new();
            /// <summary>Whose place in line it shows (null for the block on top).</summary>
            public LineRow Row;
            /// <summary>Called with the menu button when it's clicked, to open the block's menu under it.</summary>
            public Action<VisualElement> MenuClicked;
            readonly UnityEngine.UIElements.Image m_MenuButton = new();
            readonly VisualElement m_Header = new();
            readonly VisualElement m_First;
            readonly Image m_ActionIcon = new();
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
                m_ActionIcon.AddToClassList("play-mode-queue__action-icon");
                m_Header.Add(m_ActionIcon);
                m_First = StatElement(m_FirstName, m_FirstValue);
                m_Header.Add(m_First);
                var divider = new VisualElement();
                divider.AddToClassList("play-mode-queue__divider");
                m_Header.Add(divider);
                m_Header.Add(StatElement(m_SecondName, m_SecondValue));
                m_MenuButton.AddToClassList(k_MenuButtonClass);
                m_MenuButton.image = EditorGUIUtility.IconContent("_Menu").image;
                m_MenuButton.tooltip = k_MenuButtonTooltip;
                m_MenuButton.RegisterCallback<ClickEvent>(e =>
                {
                    e.StopPropagation();
                    MenuClicked?.Invoke(m_MenuButton);
                });
                m_Header.Add(m_MenuButton);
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
                    if (m_First.tooltip != block.First.Value.Tooltip)
                        m_First.tooltip = block.First.Value.Tooltip;
                    SetShown(m_ActionIcon, block.First.Value.Icon != null);
                    if (block.First.Value.Icon != null)
                        ActionIcons.Show(m_ActionIcon, block.First.Value.Icon);
                }

                SetIcon(block.Icon);

                SetText(m_Title, block.Title, hasTooltip: true);
                string purpose = string.IsNullOrWhiteSpace(block.Purpose) ? string.Empty : block.Purpose.Trim();
                SetText(m_Purpose, purpose, hasTooltip: true);
                SetShown(m_Purpose, purpose.Length > 0);
            }

            public void SetIcon(Texture icon)
            {
                if (m_Icon.image != icon)
                    m_Icon.image = icon;
                SetShown(m_Icon, icon != null);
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
