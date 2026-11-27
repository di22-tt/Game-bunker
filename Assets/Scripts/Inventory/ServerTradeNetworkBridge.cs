// R1-04E r2 — сделки отключены
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ServerTradeNetworkBridge : MonoBehaviour
{
    [Header("Legacy trade UI — отключено")]
    [SerializeField] private GameObject tradePanel;
    [SerializeField] private Button openTradeButton;
    [SerializeField] private Button closeTradeButton;
    [SerializeField] private TMP_Dropdown recipientDropdown;
    [SerializeField] private TMP_Dropdown ownSlotDropdown;
    [SerializeField] private TMP_Dropdown otherSlotDropdown;
    [SerializeField] private TMP_Text tradeSummaryText;
    [SerializeField] private TMP_Text tradeStatusText;
    [SerializeField] private Button giftButton;
    [SerializeField] private Button swapButton;
    [SerializeField] private Button acceptButton;
    [SerializeField] private Button declineButton;
    [SerializeField] private Button cancelButton;

    private void Awake()
    {
        if (tradePanel != null)
            tradePanel.SetActive(false);
    }
}