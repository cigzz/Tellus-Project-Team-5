using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace WorldSim
{
    // In-game narrator. Watches the simulation while the player plays and posts short messages on the right side of
    // the screen: what just happened ("First life!", "Drought is setting in") and what to do about it, including
    // which trait change to buy and whether it can be afforded yet.
    //
    // No scene setup needed: it adds itself to any scene that has a WorldBootstrap. You can also drop it on a
    // GameObject by hand. Set GameAdvisor.AutoCreate = false (e.g. from a settings menu) to turn it off.
    public sealed class GameAdvisor : MonoBehaviour
    {
        public static bool AutoCreate = true;

        const float PollInterval = 0.5f;     // seconds between checks (real time, works while paused)
        const float MinShowTime = 6f;
        const float SecondsPerWord = 0.32f;
        const float FadeTime = 0.4f;
        const float ReminderCooldown = 60f;  // repeatable tips (unspent DNA, heat, cold...) wait at least this long
        const int MaxQueue = 4;

        enum Tone { Info, Good, Warning }

        struct Message
        {
            public string Title, Body;
            public Tone Tone;
        }

        // --- wiring
        WorldBootstrap world;
        PlantPlacer planter;
        PlantModel model;

        // --- UI
        CanvasGroup group;
        Image panel, accent;
        TMP_Text titleText, bodyText;
        readonly Queue<Message> queue = new Queue<Message>();
        float showUntil, fadeStart = -1f;
        bool showing;

        // --- what has already been said
        readonly HashSet<string> said = new HashSet<string>();
        readonly Dictionary<string, float> lastSaid = new Dictionary<string, float>();
        int[] knownTiers;   // tiers as of the last Changed event, to spot which trait moved
        float nextPoll, startTime;
        int peakOccupied, lastOccupied, lives;
        bool wasDrought, hadLife;

        // ------------------------------------------------------------------ setup

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!AutoCreate) return;
            var boot = FindAnyObjectByType<WorldBootstrap>();
            if (boot == null || boot.gameObject.scene != scene) return;
            if (FindAnyObjectByType<GameAdvisor>() != null) return;

            var go = new GameObject("Game Advisor", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            SceneManager.MoveGameObjectToScene(go, scene);
            go.AddComponent<GameAdvisor>();
        }

        void Start()
        {
            world = FindAnyObjectByType<WorldBootstrap>();
            if (world == null) { enabled = false; return; }
            planter = world.GetComponent<PlantPlacer>();
            if (planter == null) planter = FindAnyObjectByType<PlantPlacer>();

            BuildPanel();
            startTime = Time.unscaledTime;
        }

        void OnDestroy()
        {
            if (model != null) model.TraitUpgrades.Changed -= OnTraitsChanged;
        }

        // ------------------------------------------------------------------ main loop

        void Update()
        {
            UpdateDisplay();

            if (Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + PollInterval;

            if (model == null)
            {
                model = world != null ? world.Model : null; // created in WorldBootstrap.Start
                if (model == null) return;
                knownTiers = model.TraitUpgrades.Tiers.ToArray();
                model.TraitUpgrades.Changed += OnTraitsChanged;
            }

            Watch();
        }

        void Watch()
        {
            PlantStats s = model.Stats;
            WaterStats w = WaterSystem.Latest;
            TraitsModel upgrades = model.TraitUpgrades;
            // PlantPlacer flags the very first seed before stats catch up; after that, live tile counts decide.
            bool planted = s.Occupied > 0 || (lives == 0 && planter != null && planter.HasPlanted);
            float since = Time.unscaledTime - startTime;

            // --- before the first seed
            if (!planted && !hadLife)
            {
                if (since > 4f && FindAnyObjectByType<GameplayTutorial>() == null)
                    SayOnce("intro", Tone.Info, "A barren world",
                        "Nothing lives here yet. Turn on the Temperature or Water filter and look for warm, damp lowland near the middle of the map, then left-click to plant one seed.");
                if (since > 45f)
                    SayOnce("intro-nudge", Tone.Info, "Still waiting for life",
                        "Tip: valleys collect runoff and stay wetter than peaks. A warm valley near the equator is the safest first tile.");
                return;
            }

            // --- first life (and later replants)
            if (planted && !hadLife)
            {
                hadLife = true;
                lives++;
                if (lives == 1)
                    Say(Tone.Good, "First life!",
                        "A single seedling has taken root. Leave time running: it spreads on its own to neighbouring tiles that suit it. Growing plants earn DNA, which you spend in Traits.");
                else
                    Say(Tone.Good, "Life returns",
                        "A new seedling is in the ground. This time, check the filters for the warmest, wettest ground before it spreads.");
            }

            // --- extinction
            if (hadLife && s.Occupied == 0 && lastOccupied > 0)
            {
                hadLife = false;
                peakOccupied = 0;
                Say(Tone.Warning, "The colony died out",
                    "Every plant is gone. You can plant again: pick a warmer, wetter tile, and consider spending DNA on traits that suit the planet first.");
                lastOccupied = 0;
                return;
            }
            if (s.Occupied == 0) { lastOccupied = 0; return; }

            // --- growth milestones
            if (s.Occupied >= 10) SayOnce("spreading", Tone.Good, "It's spreading",
                "Your plants have claimed their first patch of ground. Spread follows good land: the colony leans toward tiles with better temperature and water.");
            Milestone(0.01f, "1% of the planet is green", "A foothold. The edges of the colony are where it is most fragile, so watch them for die-back.");
            Milestone(0.05f, "5% coverage", "The colony is now big enough to change its own climate. Leaf colour and transpiration start to matter planet-wide.");
            Milestone(0.10f, "10% coverage", "A tenth of the planet. Growth gets harder as plants reach colder, drier land; adapt your traits for the conditions at the edge.");
            Milestone(0.20f, "20% coverage", "The planet is turning green. Keep an eye on CO2: plants lock carbon away, which slowly cools the world.");

            // --- decline
            if (s.Occupied > peakOccupied) peakOccupied = s.Occupied;
            if (peakOccupied >= 20 && s.Occupied < peakOccupied * 0.75f)
            {
                Remind("decline", Tone.Warning, "The colony is shrinking", $"{Diagnose(s, w)} {Recommend(s, w)}");
                peakOccupied = s.Occupied; // only warn again after a further drop
            }

            // --- DNA
            if (upgrades.Segments >= 1)
                SayOnce("first-dna", Tone.Info, "DNA earned",
                    $"You have a DNA segment to spend. Open Traits in the bottom-left. Lowering a trait costs 1 segment; raising one past the default costs 3+. {Recommend(s, w)}");
            if (upgrades.Segments >= 3)
                Remind("dna-banked", Tone.Info, $"{upgrades.Segments} DNA segments banked",
                    $"Unspent DNA does nothing for your plants. {Recommend(s, w)}");
            if (upgrades.Segments >= TraitsModel.MaxSegments)
                Remind("dna-full", Tone.Warning, "DNA is maxed out",
                    "You can't bank more segments, so new DNA is being wasted. Spend some in Traits.");

            // --- climate
            bool waterReady = w.RainMultiplier > 0f; // zero until the water system's first tick
            if (waterReady && !wasDrought && w.RainMultiplier < 0.8f)
            {
                wasDrought = true;
                Say(Tone.Warning, "Drought is setting in",
                    "Less rain is falling across the whole planet. Lower Transpiration keeps water in the soil; plants on high or sandy ground will suffer first.");
            }
            else if (wasDrought && w.RainMultiplier > 0.92f)
            {
                wasDrought = false;
                Say(Tone.Good, "The rains are back", "The drought has broken. A good time for the colony to push into drier land.");
            }

            if (s.MeanTemp > 32f)
                Remind("hot", Tone.Warning, "Your plants are overheating",
                    $"Average colony temperature is {s.MeanTemp:0} C. Paler leaves (higher Pigmentation) reflect sunlight, and more Transpiration cools tiles if there is water.");
            else if (s.MeanTemp < 12f)
                Remind("cold", Tone.Warning, "Your plants are cold",
                    $"Average colony temperature is {s.MeanTemp:0} C. Darker leaves (lower Pigmentation) absorb sunlight and warm the ground around them.");

            if (s.MeanWater < 0.2f)
                Remind("dry", Tone.Warning, "The colony is thirsty",
                    "Soil under your plants is drying out. Lower Transpiration so plants hold their water, or let Spread carry them toward basins and rivers.");

            if (w.IceCoverage > 0.3f)
                SayOnce("ice", Tone.Warning, "Ice is spreading",
                    "Ice reflects sunlight, which cools the planet and makes more ice. Dark-leaved plants (lower Pigmentation) push back against it.");

            if (s.MeanCo2 < 250f)
                SayOnce("co2", Tone.Info, "CO2 is running low",
                    $"Plants have pulled CO2 down to {s.MeanCo2:0} ppm. Less CO2 means less greenhouse warming, so expect the planet to cool.");

            lastOccupied = s.Occupied;
        }

        void Milestone(float coverage, string title, string body)
        {
            if (model.Stats.Coverage >= coverage) SayOnce("cov" + coverage, Tone.Good, title, body);
        }

        // ------------------------------------------------------------------ advice

        // Why the colony is struggling, from the colony-wide averages.
        static string Diagnose(PlantStats s, WaterStats w)
        {
            if (s.MeanTemp < 10f) return "It's too cold where your plants are.";
            if (s.MeanTemp > 35f) return "It's too hot where your plants are.";
            if (s.MeanWater < 0.15f) return "The soil under them is drying out.";
            if (w.RainMultiplier > 0f && w.RainMultiplier < 0.8f) return "The drought is starving them of rain.";
            return "Conditions at the edge of the colony are too harsh.";
        }

        // One concrete trait change to buy next, and whether it's affordable now.
        string Recommend(PlantStats s, WaterStats w)
        {
            PlantAttribute trait;
            int dir;
            string why;

            if (s.MeanTemp < 14f || w.IceCoverage > 0.3f) { trait = PlantAttribute.Pigmentation; dir = -1; why = "darker leaves warm a cold world"; }
            else if (s.MeanWater < 0.25f || (w.RainMultiplier > 0f && w.RainMultiplier < 0.8f)) { trait = PlantAttribute.Transpiration; dir = -1; why = "plants that sweat less survive dry spells"; }
            else if (s.MeanTemp > 30f) { trait = PlantAttribute.Pigmentation; dir = +1; why = "paler leaves reflect heat (and earn more DNA)"; }
            else if (s.Coverage < 0.05f && s.MeanSuitability > 0.55f) { trait = PlantAttribute.Spread; dir = +1; why = "conditions are good, so claim new land faster"; }
            else { trait = PlantAttribute.Canopy; dir = +1; why = "a bigger canopy grows faster and earns more DNA"; }

            TraitsModel upgrades = model.TraitUpgrades;
            int current = upgrades.Tiers[trait];
            int target = current + dir;
            if (target < 0 || target > TierTable.MaxTier)
                return $"Suggested: {trait} is already at its limit, so try Canopy or Spread instead.";

            int cost = upgrades.CostToMoveOnto(target);
            string action = $"{(dir > 0 ? "Raise" : "Lower")} {trait}";
            return upgrades.Segments >= cost
                ? $"Suggested: {action} now ({why}). You can afford it."
                : $"Suggested: {action} when you have {cost} segment{(cost == 1 ? "" : "s")} ({why}).";
        }

        // Explains which trait the player just changed.
        void OnTraitsChanged()
        {
            var tiers = model.TraitUpgrades.Tiers;
            for (int k = 0; k < tiers.Count; k++)
            {
                if (tiers[k] == knownTiers[k]) continue;
                bool up = tiers[k] > knownTiers[k];
                Say(Tone.Info, $"{(PlantAttribute)k} {(up ? "raised" : "lowered")} to tier {tiers[k]}", Effect((PlantAttribute)k, up));
                knownTiers[k] = tiers[k];
            }
        }

        static string Effect(PlantAttribute trait, bool up)
        {
            switch (trait)
            {
                case PlantAttribute.Canopy:
                    return up ? "Bigger canopy: faster growth and more DNA, and more shade keeps soil damp. It also strengthens the effect of leaf colour."
                              : "Smaller canopy: slower growth and less DNA, but leaf colour matters less.";
                case PlantAttribute.Transpiration:
                    return up ? "Plants sweat more: their tiles cool down, but soil dries faster. Best on hot, wet worlds."
                              : "Plants hold on to water: better through droughts, but they cool their surroundings less.";
                case PlantAttribute.Pigmentation:
                    return up ? "Paler leaves reflect sunlight, so the colony cools the planet. Paler plants also earn more DNA."
                              : "Darker leaves soak up sunlight, so the colony warms the planet. Good on cold worlds, but earns less DNA.";
                default:
                    return up ? "Seeds travel further: the colony expands faster, but each tile grows a little slower."
                              : "Seeds stay closer: slower expansion, but sturdier growth on each tile.";
            }
        }

        // ------------------------------------------------------------------ queue

        void SayOnce(string key, Tone tone, string title, string body)
        {
            if (!said.Add(key)) return;
            Say(tone, title, body);
        }

        void Remind(string key, Tone tone, string title, string body)
        {
            if (lastSaid.TryGetValue(key, out float t) && Time.unscaledTime - t < ReminderCooldown) return;
            lastSaid[key] = Time.unscaledTime;
            Say(tone, title, body);
        }

        void Say(Tone tone, string title, string body)
        {
            while (queue.Count >= MaxQueue) queue.Dequeue(); // stale tips make way for new ones
            queue.Enqueue(new Message { Title = title, Body = body, Tone = tone });
            Debug.Log($"[Advisor] {title}: {body}");
        }

        void UpdateDisplay()
        {
            if (group == null) return;
            float now = Time.unscaledTime;

            if (!showing && queue.Count > 0)
            {
                Message m = queue.Dequeue();
                titleText.text = m.Title;
                bodyText.text = m.Body;
                accent.color = m.Tone == Tone.Good ? new Color(0.55f, 0.88f, 0.56f)
                             : m.Tone == Tone.Warning ? new Color(0.96f, 0.62f, 0.38f)
                             : new Color(0.55f, 0.78f, 0.92f);
                titleText.color = accent.color;
                int words = m.Body.Split(' ').Length;
                showUntil = now + Mathf.Max(MinShowTime, words * SecondsPerWord);
                fadeStart = -1f;
                showing = true;
            }

            group.blocksRaycasts = showing; // an invisible panel must not swallow planting clicks
            if (!showing) { group.alpha = 0f; return; }

            // Fade in, hold, fade out. A queued message shortens the hold so nothing waits too long.
            float holdEnd = queue.Count > 1 ? Mathf.Min(showUntil, now + 2f) : showUntil;
            if (now >= holdEnd && fadeStart < 0f) fadeStart = now;
            if (fadeStart >= 0f)
            {
                group.alpha = 1f - (now - fadeStart) / FadeTime;
                if (group.alpha <= 0f) { showing = false; group.alpha = 0f; }
            }
            else group.alpha = Mathf.MoveTowards(group.alpha, 1f, Time.unscaledDeltaTime / FadeTime);
        }

        // Click the panel to dismiss the current message.
        void Dismiss()
        {
            if (showing && fadeStart < 0f) fadeStart = Time.unscaledTime;
        }

        // ------------------------------------------------------------------ UI

        void BuildPanel()
        {
            var canvas = GetComponent<Canvas>();
            if (canvas == null)
            {
                canvas = gameObject.AddComponent<Canvas>();
                gameObject.AddComponent<CanvasScaler>();
                gameObject.AddComponent<GraphicRaycaster>();
            }
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 60; // above the HUD and tutorial, below the end-game overlay
            var scaler = GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

            panel = new GameObject("Advisor Panel", typeof(Image), typeof(CanvasGroup)).GetComponent<Image>();
            panel.transform.SetParent(transform, false);
            panel.color = new Color(0.055f, 0.105f, 0.105f, 0.94f);
            RectTransform rect = panel.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0.5f);
            rect.anchoredPosition = new Vector2(-24f, 40f);
            rect.sizeDelta = new Vector2(460f, 190f);
            group = panel.GetComponent<CanvasGroup>();
            group.alpha = 0f;

            var button = panel.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            button.onClick.AddListener(Dismiss);

            accent = new GameObject("Accent", typeof(Image)).GetComponent<Image>();
            accent.transform.SetParent(rect, false);
            accent.raycastTarget = false;
            RectTransform a = accent.rectTransform;
            a.anchorMin = new Vector2(0f, 0f);
            a.anchorMax = new Vector2(0f, 1f);
            a.pivot = new Vector2(0f, 0.5f);
            a.sizeDelta = new Vector2(6f, 0f);
            a.anchoredPosition = Vector2.zero;

            titleText = AddLabel(rect, 25f, new Vector2(22f, -50f), new Vector2(-16f, -12f));
            titleText.rectTransform.anchorMin = new Vector2(0f, 1f); // top strip only
            titleText.fontStyle = FontStyles.Bold;
            titleText.alignment = TextAlignmentOptions.TopLeft;
            bodyText = AddLabel(rect, 19f, new Vector2(22f, 12f), new Vector2(-16f, -52f));
            bodyText.alignment = TextAlignmentOptions.TopLeft;
            bodyText.enableAutoSizing = true;
            bodyText.fontSizeMin = 14f;
            bodyText.fontSizeMax = 19f;
        }

        // Label stretched over the parent with the given edge offsets (min = left/bottom, max = right/top).
        static TMP_Text AddLabel(RectTransform parent, float size, Vector2 min, Vector2 max)
        {
            var label = new GameObject("Text", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(parent, false);
            label.fontSize = size;
            label.raycastTarget = false;
            RectTransform r = label.rectTransform;
            r.anchorMin = Vector2.zero;
            r.anchorMax = Vector2.one;
            r.offsetMin = min;
            r.offsetMax = max;
            return label;
        }
    }
}