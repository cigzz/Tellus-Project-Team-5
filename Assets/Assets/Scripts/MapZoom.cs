using UnityEngine;
using UnityEngine.InputSystem;

// Goes on the Grid. The tilemaps and height map are children, so they zoom and move with it.
public class MapZoom : MonoBehaviour
{
    [Tooltip("Zoom change per scroll step. 0.15 = 15% closer each step, so steps get bigger as you zoom in.")]
    public float scaleSpeed = 0.15f;
    public float minScaleFactor = 0.00001f;
    public float maxScaleFactor = 50f;

    [Tooltip("While this menu is open, scrolling moves its pages instead of zooming the map.")]
    [SerializeField] GameObject optionsMenu;

    public bool InputLocked { get; set; } // blocks scroll zoom and drag while true

    private float currentScaleFactor = 1f;
    private Vector3 startScale;

    void Start()
    {
        startScale = transform.localScale;
    }

    void Update()
    {
        if (InputLocked) return;
        if (optionsMenu != null && optionsMenu.activeInHierarchy) return;

        Vector2 mouseScreen = Mouse.current.position.ReadValue();
        Vector3 mousePosition = ScreenToWorld(mouseScreen);

        float scrollInput = Mouse.current.scroll.ReadValue().y;

        if (scrollInput != 0)
        {
            float zoomStep = scrollInput > 0 ? 1f + scaleSpeed : 1f / (1f + scaleSpeed);
            SetScaleFactor(currentScaleFactor * zoomStep, mousePosition);
        }

        // When right mouse is held and it is on the world grid, move the map with the mouse
        if (Mouse.current.rightButton.isPressed && MouseOverMap(mousePosition))
        {
            // Where the mouse was last frame (current spot minus how far it moved)
            Vector3 lastMousePosition = ScreenToWorld(mouseScreen - Mouse.current.delta.ReadValue());

            transform.position += mousePosition - lastMousePosition;
        }
    }

    // Slides the map, without zooming, so worldPoint ends up under screenPoint
    public void MoveMapTo(Vector3 worldPoint, Vector2 screenPoint)
    {
        Vector3 offset = ScreenToWorld(screenPoint) - worldPoint;
        offset.z = 0f;

        transform.position += offset;
    }

    // Zooms until the Grid's scale is gridScale, keeping worldPoint in the same spot on screen
    public void ZoomToGridScale(float gridScale, Vector3 worldPoint)
    {
        SetScaleFactor(gridScale / startScale.x, worldPoint);
    }

    void SetScaleFactor(float scaleFactor, Vector3 worldPoint)
    {
        float oldScaleFactor = currentScaleFactor;
        currentScaleFactor = Mathf.Clamp(scaleFactor, minScaleFactor, maxScaleFactor);

        transform.localScale = new Vector3(
            startScale.x * currentScaleFactor,
            startScale.y * currentScaleFactor,
            startScale.z);

        // Move the map so the zoom centers on worldPoint
        float zoomRatio = currentScaleFactor / oldScaleFactor;
        ZoomAroundPoint(worldPoint, zoomRatio);
    }

    bool MouseOverMap(Vector2 mousePosition)
    {
        return Physics2D.OverlapPoint(mousePosition, LayerMask.GetMask("Map")) != null;
    }

    // Turns a spot on the screen into a position in the world
    Vector3 ScreenToWorld(Vector2 screenPoint)
    {
        Vector3 point = screenPoint;
        point.z = Mathf.Abs(Camera.main.transform.position.z - transform.position.z);
        return Camera.main.ScreenToWorldPoint(point);
    }

    // Pushes the map toward or away from a point by the zoom amount
    void ZoomAroundPoint(Vector3 point, float zoomRatio)
    {
        Vector3 offset = transform.position - point;
        transform.position = new Vector3(
            point.x + offset.x * zoomRatio,
            point.y + offset.y * zoomRatio,
            transform.position.z);
    }
}
