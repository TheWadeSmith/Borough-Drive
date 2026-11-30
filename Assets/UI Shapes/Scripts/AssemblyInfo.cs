using System.Runtime.CompilerServices;

// The inspector, the style-asset sync and the state-tab editor all reach the serialized fields
// by name (nameof(UIShape.fillColor) and friends). Those fields are internal so customer scripts
// see only the PascalCase properties, which is the API that marks the shape dirty on write - the
// editor assembly needs the names to be VISIBLE, not public.
[assembly: InternalsVisibleTo("PrizmGames.UIShapes.Editor")]

// The web demo builds its whole UI from code, including per-state looks, which is authoring work
// the inspector normally does - so it reaches for the state blocks directly. It is dev-only and
// never ships, so it gets the same access the editor assembly has rather than forcing that
// authoring surface into the public API.
[assembly: InternalsVisibleTo("PrizmGames.UIShapes.WebDemo")]
[assembly: InternalsVisibleTo("PrizmGames.UIShapes.WebDemo.Editor")]
