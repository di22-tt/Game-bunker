using System;
using System.Reflection;
using System.Text;
using UnityEngine;


public class CanvasActivationDiagnostics : MonoBehaviour
{
    private bool applicationQuitting;


    [ContextMenu("Find Project Scripts Referencing This Canvas")]
    private void FindReferences()
    {
        MonoBehaviour[] scripts =
            UnityEngine.Object.FindObjectsByType<MonoBehaviour>(
                FindObjectsInactive.Include);


        int found = 0;


        foreach (MonoBehaviour script in scripts)
        {
            if (script == null || script == this)
                continue;


            Type scriptType = script.GetType();


            if (scriptType.Assembly != GetType().Assembly)
                continue;


            Type currentType = scriptType;


            while (currentType != null &&
                   currentType != typeof(MonoBehaviour))
            {
                FieldInfo[] fields = currentType.GetFields(
                    BindingFlags.Instance |
                    BindingFlags.Public |
                    BindingFlags.NonPublic |
                    BindingFlags.DeclaredOnly);


                foreach (FieldInfo field in fields)
                {
                    if (field.IsStatic)
                        continue;


                    object value;


                    try
                    {
                        value = field.GetValue(script);
                    }
                    catch
                    {
                        continue;
                    }


                    GameObject referencedObject = null;


                    if (value is GameObject referencedGameObject)
                    {
                        referencedObject = referencedGameObject;
                    }
                    else if (value is Component referencedComponent &&
                             referencedComponent != null)
                    {
                        referencedObject = referencedComponent.gameObject;
                    }


                    if (referencedObject != gameObject)
                        continue;


                    found++;


                    Debug.LogWarning(
                        $"Ссылка на корневой Canvas:\n" +
                        $"Объект: {GetObjectPath(script.transform)}\n" +
                        $"Компонент: {scriptType.Name}\n" +
                        $"Поле: {field.Name}",
                        script);
                }


                currentType = currentType.BaseType;
            }
        }


        Debug.Log(
            $"Проверка ссылок Canvas завершена. Найдено: {found}.",
            this);
    }


    private void OnDisable()
    {
        if (!Application.isPlaying || applicationQuitting)
            return;


        var message = new StringBuilder();


        message.AppendLine("CanvasActivationDiagnostics: объект или компонент отключён.");
        message.AppendLine($"Объект: {GetObjectPath(transform)}");
        message.AppendLine($"activeSelf: {gameObject.activeSelf}");
        message.AppendLine($"activeInHierarchy: {gameObject.activeInHierarchy}");
        message.AppendLine($"Компонент диагностики enabled: {enabled}");
        message.AppendLine("Стек вызовов:");
        message.AppendLine(Environment.StackTrace);


        Debug.LogWarning(message.ToString(), this);
    }


    private void OnApplicationQuit()
    {
        applicationQuitting = true;
    }


    private static string GetObjectPath(Transform target)
    {
        string path = target.name;


        while (target.parent != null)
        {
            target = target.parent;
            path = target.name + "/" + path;
        }

        return path;
    }
}