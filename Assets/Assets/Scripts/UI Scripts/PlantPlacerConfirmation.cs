using System;
using UnityEngine;
using UnityEngine.UI;

namespace WorldSim
{
    // Yes/No menu that pauses the simulation until the player answers.
    // The menu object is a clear full-screen image so other UI can't be clicked while it is open.
    public class PlantPlacerConfirmation : MonoBehaviour
    {
        [SerializeField] GameObject menu;
        [SerializeField] Button yesButton;
        [SerializeField] Button noButton;

        TickEngine tickEngine;
        Action<bool> onAnswer;

        public bool IsOpen => menu.activeSelf;

        void Awake()
        {
            tickEngine = FindAnyObjectByType<TickEngine>();
            yesButton.onClick.AddListener(() => Answer(true));
            noButton.onClick.AddListener(() => Answer(false));
            menu.SetActive(false);
        }

        public void Open(Action<bool> answerCallback)
        {
            onAnswer = answerCallback;
            tickEngine.Paused = true;
            menu.SetActive(true);
        }

        void Answer(bool confirmed)
        {
            menu.SetActive(false);
            tickEngine.Paused = false;
            onAnswer?.Invoke(confirmed);
        }
    }
}
