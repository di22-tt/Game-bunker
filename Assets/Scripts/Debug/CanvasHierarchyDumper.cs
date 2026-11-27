#if UNITY_EDITOR
// UI-DUMP-01 r2
using System.Text;
using UnityEditor;
using UnityEngine;

public static class CanvasHierarchyDumper
{
    [MenuItem("Bunker/Dump Selected Canvas Hierarchy")]
    private static void DumpSelectedCanvas()
    {
        if (Selection.activeGameObject == null)
        {
            Debug.LogWarning("Сначала выбери Canvas в Hierarchy, затем открой Bunker → Dump Selected Canvas Hierarchy.");
            return;
        }

        var root = Selection.activeGameObject;
        var builder = new StringBuilder();

        AppendObject(root, 0, builder);

        string path = "Assets/Scripts/Debug/CanvasHierarchyDump.txt";
        System.IO.File.WriteAllText(path, builder.ToString());
        AssetDatabase.Refresh();

        Debug.Log($"Иерархия Canvas сохранена:\n{path}\n\n{builder}", root);
    }

    private static void AppendObject(GameObject gameObject, int depth, StringBuilder builder)
    {
        string indent = new string(' ', depth * 2);
        builder.AppendLine($"{indent}{gameObject.name}");

        var rect = gameObject.GetComponent<RectTransform>();

        if (rect != null)
        {
            builder.AppendLine(
                $"{indent}  RectTransform: " +
                $"anchors=({rect.anchorMin.x:F2},{rect.anchorMin.y:F2})-({rect.anchorMax.x:F2},{rect.anchorMax.y:F2}), " +
                $"pivot=({rect.pivot.x:F2},{rect.pivot.y:F2}), " +
                $"anchoredPosition=({rect.anchoredPosition.x:F1},{rect.anchoredPosition.y:F1}), " +
                $"sizeDelta=({rect.sizeDelta.x:F1},{rect.sizeDelta.y:F1})");
        }

        var components = gameObject.GetComponents<Component>();

        foreach (var component in components)
        {
            if (component == null)
            {
                builder.AppendLine($"{indent}  [Missing Script]");
                continue;
            }

            builder.AppendLine($"{indent}  Component: {component.GetType().Name}");

            if (component is TMPro.TMP_Dropdown dropdown)
                builder.AppendLine($"{indent}    Options: {dropdown.options.Count}");

            if (component is UnityEngine.UI.Button button)
                builder.AppendLine($"{indent}    Interactable: {button.interactable}");

            if (component is TMPro.TMP_Text text)
                builder.AppendLine($"{indent}    Text: \"{text.text}\"");

            if (component is UnityEngine.UI.Image image)
                builder.AppendLine($"{indent}    Image sprite: {(image.sprite == null ? "none" : image.sprite.name)}");
        }

        for (int i = 0; i < gameObject.transform.childCount; i++)
            AppendObject(gameObject.transform.GetChild(i).gameObject, depth + 1, builder);
    }
}
#endif
