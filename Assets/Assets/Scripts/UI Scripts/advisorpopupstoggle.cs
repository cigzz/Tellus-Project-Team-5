using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace WorldSim
{
    // Attach to a UI Button. Clicking it shows or hides the advisor popups.
    // Optionally assign a label to display the current state.
    [RequireComponent(typeof(Button))]
    public sealed class AdvisorPopupToggle : MonoBehaviour
    {

        Button button;

        void Awake()
        {
            button = GetComponent<Button>();
        }

        void OnEnable()
        {
            button.onClick.AddListener(Toggle);
            Refresh();
        }

        void OnDisable()
        {
            button.onClick.RemoveListener(Toggle);
            Refresh();
        }

        public void Toggle()
        {
            GameAdvisor.PopupsEnabled = !GameAdvisor.PopupsEnabled;
            Debug.Log($"[AdvisorToggle] popups enabled = {GameAdvisor.PopupsEnabled}", this);
            Refresh();
        }

        void Refresh()
        {
            bool on = GameAdvisor.PopupsEnabled;
        }
    }
}