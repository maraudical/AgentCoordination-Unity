using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    /// <summary>
    /// A modal question with one button per choice, each beside what it does. Unity's own dialogs take three buttons at
    /// most and count closing them as one of the three; here closing the window (its X, or Esc) chooses nothing. Laid
    /// out by ChoiceDialog.uxml and styled by ChoiceDialog.uss beside this script.
    /// </summary>
    internal sealed class ChoiceDialog : EditorWindow
    {
        /// <summary>One choice: its button's text and what it does.</summary>
        internal readonly struct Choice
        {
            public readonly string Label;
            public readonly string Explanation;

            public Choice(string label, string explanation)
            {
                Label = label;
                Explanation = explanation;
            }
        }

        const float k_Width = 480;
        const float k_Height = 120;
        const float k_HeightPerChoice = 56;

        string m_Message;
        List<Choice> m_Choices;
        int m_Chosen = -1;

        /// <summary>
        /// Asks <paramref name="message"/> and waits for the answer: the index of the choice taken, or -1 when the window
        /// was closed without one.
        /// </summary>
        public static int Ask(string title, string message, params Choice[] choices)
        {
            var window = CreateInstance<ChoiceDialog>();
            window.titleContent = new GUIContent(title);
            window.m_Message = message;
            window.m_Choices = new List<Choice>(choices);
            var size = new Vector2(k_Width, k_Height + k_HeightPerChoice * choices.Length);
            var main = EditorGUIUtility.GetMainWindowPosition();
            window.minSize = size;
            window.position = new Rect(main.center - size / 2, size);
            window.ShowModalUtility();
            int chosen = window.m_Chosen;
            return chosen;
        }

        void CreateGUI()
        {
            string folder = PlayModeLock.EditorFolder;
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>($"{folder}/ChoiceDialog.uxml");
            var style = AssetDatabase.LoadAssetAtPath<StyleSheet>($"{folder}/ChoiceDialog.uss");
            tree.CloneTree(rootVisualElement);
            rootVisualElement.styleSheets.Add(style);
            rootVisualElement.Q<Label>("messageLabel").text = m_Message;
            var list = rootVisualElement.Q("choiceList");
            for (int i = 0; i < m_Choices.Count; i++)
            {
                int index = i;
                var row = new VisualElement();
                row.AddToClassList("choice-dialog__choice");
                var button = new Button(() => Choose(index)) { text = m_Choices[i].Label };
                button.AddToClassList("choice-dialog__button");
                var explanation = new Label(m_Choices[i].Explanation);
                explanation.AddToClassList("choice-dialog__explanation");
                row.Add(button);
                row.Add(explanation);
                list.Add(row);
            }
            rootVisualElement.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                    Close();
            }, TrickleDown.TrickleDown);
        }

        void Choose(int index)
        {
            m_Chosen = index;
            Close();
        }
    }
}
