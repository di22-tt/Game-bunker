// INPUT-PLACEHOLDER-01 r1 — скрытие подсказки при фокусе
using TMPro;
using UnityEngine;


[DisallowMultipleComponent]
[RequireComponent(typeof(TMP_InputField))]
public sealed class InputPlaceholderOnFocus : MonoBehaviour
{
    private TMP_InputField input;
    private CanvasGroup placeholderGroup;
    private float originalAlpha;


    private void Awake()
    {
        input = GetComponent<TMP_InputField>();

        if (input.placeholder == null)
        {
            Debug.LogError(
                "InputPlaceholderOnFocus: у TMP Input Field " +
                "не назначен Placeholder.",
                this);

            enabled = false;
            return;
        }

        placeholderGroup =
            input.placeholder.GetComponent<CanvasGroup>();

        if (placeholderGroup == null)
        {
            placeholderGroup =
                input.placeholder.gameObject.AddComponent<CanvasGroup>();
        }

        originalAlpha = placeholderGroup.alpha;
        placeholderGroup.blocksRaycasts = false;
        placeholderGroup.interactable = false;
    }


    private void LateUpdate()
    {
        if (input == null || placeholderGroup == null)
        {
            return;
        }

        placeholderGroup.alpha =
            input.isFocused ? 0f : originalAlpha;
    }


    private void OnDisable()
    {
        if (placeholderGroup != null)
        {
            placeholderGroup.alpha = originalAlpha;
        }
    }
}