using UnityEngine;
using UnityEngine.UI;

namespace WorldSim
{
    //script to create or use arrow sprites in a prefab then shows/hides them per step, script also animates
    //rect transform to give pointing animation
    //setup: make  prefab "CallToAction" in Resources folder, put this on root and add a child image with arrow
    //sprite, build fallback arrow if no prefab
    public sealed class CallToAction : MonoBehaviour
    {
        const string PrefabPath = "CallToAction";
        const string FallbackSpritePath = "CallToActionArrow";

        //side of button/scroll arrow spawns on
        public enum Side { Auto, Left, Right, Above, Below }

        //what to point at per step
        public sealed class Step
        {
            public readonly Side side;
            public readonly string[] names;

            public Step(Side side, params string[] names)
            {
                this.side = side;
                this.names = names;
            }
        }

        [Header("Arrow")]
        [SerializeField] RectTransform arrow;
        [SerializeField] float spriteFacingDegrees = 0f; //direction arrow points to

        [Header("Motion")]
        [SerializeField] float gap = 12f;          //gap between arrow and button
        [SerializeField] float bobDistance = 24f;  //distance arrow moves
        [SerializeField] float bobSpeed = 6f;

        RectTransform guideRect;
        Step current;
        RectTransform[] targets;
        float nextSearch;
        readonly Vector3[] corners = new Vector3[4];

        //spawn prefab under canvas
        public static CallToAction Create(Canvas parent)
        {
            CallToAction cta;
            CallToAction prefab = Resources.Load<CallToAction>(PrefabPath);
            if (prefab != null)
            {
                cta = Instantiate(prefab, parent.transform, false);
                cta.name = "Call To Action";
            }
            else
            {
                Debug.LogWarning("CallToAction: no 'CallToAction' prefab found in a Resources folder, using a plain default arrow.");
                var go = new GameObject("Call To Action", typeof(RectTransform));
                go.transform.SetParent(parent.transform, false);
                cta = go.AddComponent<CallToAction>();

                var arrowObject = new GameObject("Arrow", typeof(RectTransform), typeof(Image));
                arrowObject.transform.SetParent(go.transform, false);
                var image = arrowObject.GetComponent<Image>();
                image.sprite = Resources.Load<Sprite>(FallbackSpritePath);
                image.color = new Color(1f, 0.85f, 0.2f);
                cta.arrow = image.rectTransform;
                cta.arrow.sizeDelta = new Vector2(64f, 64f);
            }

            cta.Init(parent);
            return cta;
        }

        void Init(Canvas parent)
        {
            guideRect = (RectTransform)parent.transform;

            if (arrow == null)
            {
                Image image = GetComponentInChildren<Image>(true);
                if (image != null) arrow = image.rectTransform;
            }
            if (arrow == null || arrow.gameObject == gameObject)
            {
                Debug.LogWarning("CallToAction: needs an Image child to use as the arrow.");
                enabled = false;
                return;
            }

            //dont let arrow block clicks
            foreach (Graphic g in GetComponentsInChildren<Graphic>(true))
                g.raycastTarget = false;

            transform.SetAsLastSibling(); //draw above rest of guide
            arrow.gameObject.SetActive(false);
        }

        public void Show(Step step)
        {
            if (step == current) return;
            current = step;
            targets = new RectTransform[step.names.Length];
            Resolve();
        }

        public void Hide()
        {
            if (current == null) return;
            current = null;
            targets = null;
            SetArrowVisible(false);
        }

        //lookup targets
        void Resolve()
        {
            nextSearch = Time.unscaledTime + 1f;
            for (int i = 0; i < targets.Length; i++)
            {
                if (targets[i] == null) targets[i] = FindByName(current.names[i]);
            }
        }

        bool HasMissingTarget()
        {
            foreach (RectTransform t in targets)
                if (t == null) return true;
            return false;
        }

        //find ui object by name
        RectTransform FindByName(string objectName)
        {
            RectTransform inactive = null;
            foreach (RectTransform rt in FindObjectsByType<RectTransform>(FindObjectsInactive.Include))
            {
                if (rt.name != objectName || rt.gameObject.scene != gameObject.scene) continue;
                if (rt.IsChildOf(guideRect)) continue;
                if (rt.gameObject.activeInHierarchy) return rt;
                if (inactive == null) inactive = rt;
            }
            return inactive;
        }

        void LateUpdate()
        {
            if (current == null) return;

            //search for nonexisting targets
            if (Time.unscaledTime >= nextSearch && HasMissingTarget()) Resolve();

            RectTransform target = null;
            foreach (RectTransform t in targets)
            {
                if (t != null && t.gameObject.activeInHierarchy)
                {
                    target = t;
                    break;
                }
            }

            if (target == null)
            {
                SetArrowVisible(false);
                return;
            }

            SetArrowVisible(true);
            Place(target, current.side);
        }

        void SetArrowVisible(bool visible)
        {
            if (arrow.gameObject.activeSelf != visible) arrow.gameObject.SetActive(visible);
        }

        //position/rotate arrow next to target
        void Place(RectTransform target, Side side)
        {
            Canvas targetCanvas = target.GetComponentInParent<Canvas>();
            Camera cam = null;
            if (targetCanvas != null && targetCanvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                cam = targetCanvas.rootCanvas.worldCamera;

            target.GetWorldCorners(corners);
            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            for (int i = 0; i < 4; i++)
            {
                Vector2 screen = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(guideRect, screen, null, out Vector2 local);
                min = Vector2.Min(min, local);
                max = Vector2.Max(max, local);
            }
            Vector2 center = (min + max) * 0.5f;

            if (side == Side.Auto)
            {
                //keep arrow on screen
                Rect canvasRect = guideRect.rect;
                float nx = (center.x - canvasRect.center.x) / (canvasRect.width * 0.5f);
                float ny = (center.y - canvasRect.center.y) / (canvasRect.height * 0.5f);
                side = Mathf.Abs(nx) >= Mathf.Abs(ny)
                    ? (nx < 0f ? Side.Right : Side.Left)
                    : (ny < 0f ? Side.Above : Side.Below);
            }

            //anchor targets edge for arrow to point to
            Vector2 dir, anchor;
            switch (side)
            {
                case Side.Right: dir = Vector2.left; anchor = new Vector2(max.x, center.y); break;
                case Side.Left: dir = Vector2.right; anchor = new Vector2(min.x, center.y); break;
                case Side.Above: dir = Vector2.down; anchor = new Vector2(center.x, max.y); break;
                default: dir = Vector2.up; anchor = new Vector2(center.x, min.y); break;
            }

            //keep arrow animated while paused
            float bob = (Mathf.Sin(Time.unscaledTime * bobSpeed) * 0.5f + 0.5f) * bobDistance;
            float halfLength = Mathf.Max(arrow.rect.width, arrow.rect.height) * 0.5f;
            Vector2 position = anchor - dir * (gap + halfLength + bob);

            arrow.position = guideRect.TransformPoint(position);
            arrow.rotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - spriteFacingDegrees);
        }
    }
}