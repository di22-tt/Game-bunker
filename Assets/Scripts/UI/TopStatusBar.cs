using TMPro;
using UnityEngine;

public class TopStatusBar : MonoBehaviour
{
    [SerializeField] private TMP_Text weekText;
    [SerializeField] private TMP_Text healthText;
    [SerializeField] private TMP_Text statusText;

    internal void BindEconomy(BunkerSession session)
    {
        if (weekText == null || healthText == null || statusText == null)
            return;

        gameObject.AddComponent<BunkerConditionView>().Initialize(session, weekText, healthText, statusText);
    }

    public void SetWeek(int week)
    {
        gameObject.SetActive(true);

        if (weekText != null)
            weekText.text = "НЕДЕЛЯ " + week;
    }

    public void SetStatus(string status)
    {
        gameObject.SetActive(true);

        if (statusText != null)
            statusText.text = status ?? "";
    }

    public void SetHealth(int currentHp, int maxHp)
    {
        gameObject.SetActive(true);

        if (healthText == null)
            return;

        if (currentHp <= 0)
        {
            healthText.text =
                "Ваше HP: 0/" + maxHp + " · персонаж погиб";
            return;
        }

        healthText.text =
            "Ваше HP: " + currentHp + "/" + maxHp;
    }

    public void ClearHealth()
    {
        if (healthText != null)
            healthText.text = "Ваше HP: —";
    }
}
