using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Removes the hidden renderer objects an undo can leave behind.
    /// </summary>
    /// <remarks>
    /// A renderer object is built at render time, so the undo system never learns about it. Undoing
    /// the creation of a shape therefore takes the shape away and leaves its renderers parented to
    /// nothing. They are hidden and are never saved, so nothing sees them again, but they stay in
    /// memory for the rest of the session.
    ///
    /// Only objects the shape itself built are removed here. A renderer that shares a user's
    /// GameObject is left alone: that object belongs to the user, and the undo system owns it.
    /// </remarks>
    [InitializeOnLoad]
    static class UIShapeUndoCleanup
    {
        static UIShapeUndoCleanup() => Undo.undoRedoPerformed += Clean;

        static void Clean()
        {
            UIShapeRenderer[] all = Resources.FindObjectsOfTypeAll<UIShapeRenderer>();
            for (int i = 0; i < all.Length; i++)
            {
                UIShapeRenderer r = all[i];
                // A renderer gets its source in the same call that builds it, so a missing one means
                // the shape has gone.
                if (r == null || r.Source != null) continue;
                GameObject go = r.gameObject;
                if ((go.hideFlags & HideFlags.HideInHierarchy) == 0) continue;
                Object.DestroyImmediate(go);
            }
        }
    }
}
