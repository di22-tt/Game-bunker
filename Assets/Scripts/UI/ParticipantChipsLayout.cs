// UI-PARTICIPANT-CHIPS-01 r1
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[ExecuteAlways]
[DisallowMultipleComponent]
[RequireComponent(typeof(RectTransform))]
[RequireComponent(typeof(LayoutElement))]
public class ParticipantChipsLayout : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private RectTransform chipsContainer;

    [Header("Participant block")]
    [SerializeField, Min(0f)] private float horizontalInset = 14f;
    [SerializeField, Min(0f)] private float chipsTop = 96f;
    [SerializeField, Min(0f)] private float bottomInset = 14f;

    [Header("Chips")]
    [SerializeField, Min(1f)] private float chipHeight = 26f;
    [SerializeField, Min(0f)] private float horizontalPadding = 8f;
    [SerializeField, Min(0f)] private float horizontalSpacing = 6f;
    [SerializeField, Min(0f)] private float verticalSpacing = 6f;

    private RectTransform rowRect;
    private LayoutElement rowLayout;

    private void OnEnable()
    {
        CacheComponents();
        RefreshLayout();
    }

    private void LateUpdate()
    {
        RefreshLayout();
    }

    private void CacheComponents()
    {
        if (rowRect == null)
            rowRect = GetComponent<RectTransform>();

        if (rowLayout == null)
            rowLayout = GetComponent<LayoutElement>();
    }

    [ContextMenu("Refresh Chips Layout")]
    public void RefreshLayout()
    {
        CacheComponents();

        if (chipsContainer == null || rowRect == null || rowLayout == null)
            return;

        float availableWidth = rowRect.rect.width - horizontalInset * 2f;

        if (availableWidth <= horizontalPadding * 2f + 1f)
            return;

        SetAnchors(
            chipsContainer,
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(0.5f, 1f));

        SetPosition(chipsContainer, new Vector2(0f, -chipsTop));

        float x = 0f;
        float y = 0f;
        int count = 0;

        for (int i = 0; i < chipsContainer.childCount; i++)
        {
            Transform child = chipsContainer.GetChild(i);

            if (!child.gameObject.activeSelf || child is not RectTransform chipRect)
                continue;

            TMP_Text label = chipRect.GetComponentInChildren<TMP_Text>(true);

            if (label == null)
                continue;

            float textWidth = label.GetPreferredValues(
                label.text,
                Mathf.Infinity,
                Mathf.Infinity).x;

            float chipWidth = Mathf.Min(
                availableWidth,
                Mathf.Ceil(textWidth) + horizontalPadding * 2f);

            chipWidth = Mathf.Max(
                Mathf.Min(horizontalPadding * 2f + 1f, availableWidth),
                chipWidth);

            if (x > 0f && x + chipWidth > availableWidth + 0.01f)
            {
                x = 0f;
                y += chipHeight + verticalSpacing;
            }

            SetAnchors(
                chipRect,
                new Vector2(0f, 1f),
                new Vector2(0f, 1f),
                new Vector2(0f, 1f));

            SetPosition(chipRect, new Vector2(x, -y));
            SetSize(chipRect, new Vector2(chipWidth, chipHeight));

            RectTransform labelRect = label.rectTransform;

            SetAnchors(
                labelRect,
                Vector2.zero,
                Vector2.one,
                new Vector2(0.5f, 0.5f));

            SetPosition(labelRect, Vector2.zero);
            SetSize(labelRect, new Vector2(-horizontalPadding * 2f, 0f));

            x += chipWidth + horizontalSpacing;
            count++;
        }

        float chipsHeight = count > 0 ? y + chipHeight : 0f;

        SetSize(
            chipsContainer,
            new Vector2(-horizontalInset * 2f, chipsHeight));

        float rowHeight = chipsTop + chipsHeight + bottomInset;

        if (!Mathf.Approximately(rowLayout.minHeight, rowHeight))
            rowLayout.minHeight = rowHeight;

        if (!Mathf.Approximately(rowLayout.preferredHeight, rowHeight))
            rowLayout.preferredHeight = rowHeight;

        if (!Mathf.Approximately(rowLayout.flexibleHeight, 0f))
            rowLayout.flexibleHeight = 0f;
    }

    private static void SetAnchors(
        RectTransform target,
        Vector2 min,
        Vector2 max,
        Vector2 pivot)
    {
        if (target.anchorMin != min)
            target.anchorMin = min;

        if (target.anchorMax != max)
            target.anchorMax = max;

        if (target.pivot != pivot)
            target.pivot = pivot;
    }

    private static void SetPosition(RectTransform target, Vector2 value)
    {
        if ((target.anchoredPosition - value).sqrMagnitude > 0.001f)
            target.anchoredPosition = value;
    }

    private static void SetSize(RectTransform target, Vector2 value)
    {
        if ((target.sizeDelta - value).sqrMagnitude > 0.001f)
            target.sizeDelta = value;
    }
}