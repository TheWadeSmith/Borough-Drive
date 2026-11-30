"""Classify mapped destinations for the driving map. The renderer controls density by zoom."""
# Tile order in the shared MapPlaceIcons texture.
ATLAS_KEYS = ("landmark","civic","medical","rail","culture","park","school","parking","lodging","food","bus","shop")

CATEGORIES = {
    "civic": "courthouse townhall town_hall public_building library police fire_station post_office community_centre",
    "medical": "hospital clinic doctors pharmacy healthcare",
    "rail": "station halt tram_stop subway_entrance ferry_terminal railway_station",
    "culture": "museum gallery arts_centre theatre cinema aquarium zoo",
    "landmark": "attraction monument memorial castle ruins archaeological_site lighthouse viewpoint place_of_worship",
    "park": "park garden nature_reserve recreation_ground national_park",
    "school": "school university college kindergarten",
    "parking": "parking multi-storey",
    "lodging": "hotel hostel motel guest_house",
    "food": "restaurant cafe fast_food pub bar food_court ice_cream biergarten",
    "bus": "bus_stop bus_station",
}
BY_TAG = {tag: category for category, tags in CATEGORIES.items() for tag in tags.split()}

def category(tags):
    if tags.get("access") in ("private", "no") or tags.get("disused") == "yes":
        return ""
    for key in ("amenity", "railway", "tourism", "historic", "leisure", "healthcare", "boundary", "highway", "man_made"):
        match = BY_TAG.get(tags.get(key))
        if match:
            if match=="landmark" and not (tags.get("name") or tags.get("wikidata") or tags.get("wikipedia")):
                continue
            return match
    if tags.get("public_transport") == "station":
        return "bus" if tags.get("bus") == "yes" else "rail"
    if tags.get("shop") not in (None, "", "no", "vacant"):
        return "shop"
    return ""

def tile_category(properties):
    for key in ("subclass", "class"):
        value = properties.get(key)
        if value in BY_TAG:
            return BY_TAG[value]
        if value == "shop":
            return "shop"
    return ""

