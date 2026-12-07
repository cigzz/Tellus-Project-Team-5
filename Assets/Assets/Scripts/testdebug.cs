
using UnityEngine;

public class CanvasSortingDebug : MonoBehaviour
{
    void Start()
    {
        Canvas[] canvases = FindObjectsByType<Canvas>(
            FindObjectsInactive.Include
        );

        foreach (Canvas canvas in canvases)
        {
            Debug.Log(
                $"CANVAS: {GetPath(canvas.transform)} | " +
                $"Mode: {canvas.renderMode} | " +
                $"Override: {canvas.overrideSorting} | " +
                $"Layer: {canvas.sortingLayerName} | " +
                $"Order: {canvas.sortingOrder}"
            );
        }
    }

    string GetPath(Transform t)
    {
        string path = t.name;

        while (t.parent != null)
        {
            t = t.parent;
            path = t.name + "/" + path;
        }

        return path;
    }
}
