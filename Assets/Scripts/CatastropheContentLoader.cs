// PROLOGUE-02 r1 — чтение готового JSON катастроф
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;


[Serializable]
public sealed class CatastropheDefinition
{
    public string id;
    public string title;
    public string short_description;
    public string illustration_id;
    public string prologue_text;

    // Совместимость с существующим PrologueController.
    public string illustrationId => illustration_id;
    public string prologue => prologue_text;
}


[Serializable]
public sealed class CatastropheFile
{
    public CatastropheDefinition[] catastrophes;
}


[DisallowMultipleComponent]
public sealed class CatastropheContentLoader : MonoBehaviour
{
    private const string ContentFileName = "catastrophes.json";
    private const int MaxPrologueWords = 120;

    private CatastropheDefinition[] loadedCatastrophes =
        Array.Empty<CatastropheDefinition>();

    public bool IsLoaded { get; private set; }
    public int CatastropheCount => loadedCatastrophes.Length;


    private void Awake()
    {
        TryLoad();
    }


    [ContextMenu("Validate Catastrophe Content")]
    public void ValidateCatastropheContent()
    {
        TryLoad();
    }


    public bool TryLoad()
    {
        IsLoaded = false;
        loadedCatastrophes = Array.Empty<CatastropheDefinition>();

        string path = Path.Combine(
            Application.streamingAssetsPath,
            "Content",
            ContentFileName);

        if (!File.Exists(path))
        {
            Debug.LogError(
                "Катастрофы не загружены: файл не найден.\n" + path,
                this);
            return false;
        }

        CatastropheFile file;

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);

            if (string.IsNullOrWhiteSpace(json))
            {
                Debug.LogError(
                    "Катастрофы не загружены: catastrophes.json пуст.",
                    this);
                return false;
            }

            file = JsonUtility.FromJson<CatastropheFile>(json);
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "Не удалось прочитать catastrophes.json:\n" +
                exception.Message,
                this);
            return false;
        }

        if (file == null ||
            file.catastrophes == null ||
            file.catastrophes.Length == 0)
        {
            Debug.LogError(
                "Катастрофы не загружены: нужен непустой массив catastrophes.",
                this);
            return false;
        }

        var errors = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var illustrationIds = new HashSet<string>(StringComparer.Ordinal);

        for (int index = 0; index < file.catastrophes.Length; index++)
        {
            CatastropheDefinition catastrophe = file.catastrophes[index];
            string location = $"catastrophes[{index}]";

            if (catastrophe == null)
            {
                errors.Add(location + ": запись катастрофы отсутствует.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(catastrophe.id))
            {
                errors.Add(location + ": отсутствует id.");
            }
            else
            {
                location += $" (id: {catastrophe.id})";

                if (catastrophe.id != catastrophe.id.Trim())
                {
                    errors.Add(
                        location + ": пробелы по краям id запрещены.");
                }

                if (!ids.Add(catastrophe.id))
                {
                    errors.Add(location + ": повторяется id.");
                }
            }

            if (string.IsNullOrWhiteSpace(catastrophe.title))
            {
                errors.Add(location + ": отсутствует title.");
            }

            if (string.IsNullOrWhiteSpace(catastrophe.illustration_id))
            {
                errors.Add(location + ": отсутствует illustration_id.");
            }
            else
            {
                if (catastrophe.illustration_id !=
                    catastrophe.illustration_id.Trim())
                {
                    errors.Add(
                        location +
                        ": пробелы по краям illustration_id запрещены.");
                }

                if (!illustrationIds.Add(catastrophe.illustration_id))
                {
                    errors.Add(
                        location + ": повторяется illustration_id.");
                }
            }

            if (string.IsNullOrWhiteSpace(catastrophe.prologue_text))
            {
                errors.Add(location + ": отсутствует prologue_text.");
            }
            else
            {
                int wordCount = CountWords(catastrophe.prologue_text);

                if (wordCount > MaxPrologueWords)
                {
                    errors.Add(
                        location +
                        $": prologue_text содержит {wordCount} слов, " +
                        $"максимум {MaxPrologueWords}.");
                }
            }
        }

        if (errors.Count > 0)
        {
            Debug.LogError(
                "Катастрофы не загружены. Ошибки проверки:\n- " +
                string.Join("\n- ", errors),
                this);
            return false;
        }

        loadedCatastrophes = file.catastrophes;
        IsLoaded = true;

        Debug.Log(
            $"Катастрофы проверены и загружены: {CatastropheCount}. " +
            "Поля prologue_text и illustration_id прочитаны.",
            this);

        return true;
    }


    public bool TryGetCatastrophe(
        int index,
        out CatastropheDefinition catastrophe)
    {
        catastrophe = null;

        if (!IsLoaded ||
            index < 0 ||
            index >= loadedCatastrophes.Length)
        {
            return false;
        }

        catastrophe = loadedCatastrophes[index];
        return true;
    }


    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        string[] words = text.Split(
            (char[])null,
            StringSplitOptions.RemoveEmptyEntries);

        return words.Length;
    }
}