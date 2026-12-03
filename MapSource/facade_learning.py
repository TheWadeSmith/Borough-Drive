"""Shadow evaluation for ordinary Mid-Atlantic house wall materials."""

_ASSESSMENT_SOURCES = {
    "https://opendata.maryland.gov/d/gx8c-a963",
    "https://opendata.maryland.gov/resource/gx8c-a963.json",
}
_ADDRESS_MATCHES = {"street address", "municipal entrance address"}
_MAPPED_CLASSES = {
    "brick": "brick",
    "siding": "siding", "clapboard": "siding", "weatherboard": "siding", "vinyl": "siding",
    "stone": "stone", "granite": "stone", "limestone": "stone", "sandstone": "stone",
    "concrete": "concrete", "concrete_block": "concrete", "cement_block": "concrete",
    "stucco": "stucco",
}
_ASSESSMENT_CLASSES = {
    "brick (007)": "brick", "brick veneer (106)": "brick",
    "face brick (107)": "brick", "com brick (108)": "brick",
    "siding (001)": "siding",
    "stone (008)": "stone", "stone (110)": "stone",
    "block (006)": "concrete", "concrete (111)": "concrete", "block (112)": "concrete",
    "stucco (005)": "stucco", "stucco (103)": "stucco",
}
_HOUSES = {"house", "residential", "detached", "semidetached_house", "terrace"}
_COLOR_TAGS = (
    "building:colour", "building:color", "building:facade:colour",
    "building:facade:color", "facade:colour", "facade:color",
)


def material_evidence(tags, survey):
    """Use only explicit opaque wall classes or address-matched Maryland wall codes."""
    derived = tags.get("_ovFields") or ()
    mapped = [
        value.strip().lower()
        for key in ("building:facade:material", "building:material")
        if key not in derived and (value := tags.get(key))
    ]
    if mapped:
        classes = {_MAPPED_CLASSES.get(value) for value in mapped}
        if None in classes or len(classes) != 1:
            return None
        label = classes.pop()
    else:
        label = None
    if survey.get("masonryOpeningAgreement") or survey.get("tenantWall"):
        return None
    survey_label = None
    if survey.get("source") in _ASSESSMENT_SOURCES and survey.get("match") in _ADDRESS_MATCHES:
        wall = (survey.get("wall") or "").strip().lower()
        survey_label = _ASSESSMENT_CLASSES.get(wall)
    if label and (not survey_label or survey_label == label):
        return label, "mapped"
    if survey_label and not label:
        return survey_label, "survey"
    return None


def context(tags, use, area, attached):
    """Represent shapes whose native masked finish is defined by the existing house rule."""
    if (use not in _HOUSES or use != tags.get("building:use", tags.get("building"))
            or not 45 <= area <= 360 or any(tags.get(key) for key in _COLOR_TAGS)):
        return None
    if use == "terrace":
        return "mid-atlantic:row", "brick"
    if attached:
        # Generic attached houses also use frontage span and eave tests.
        return None
    size = "small" if area < 120 else "large"
    return f"mid-atlantic:detached:{size}", "siding"


def shadow_material(learner, feature, latitude, longitude, group, baseline, tags, survey, documented_wall):
    """Buffer a source observation or record an eligible prediction without changing the wall."""
    if evidence := material_evidence(tags, survey):
        label, source = evidence
        learner.observe("facade", feature, latitude, longitude, group, baseline, label, source)
        return None
    if (documented_wall or survey.get("wall") or survey.get("tenantWall")
            or survey.get("masonryOpeningAgreement") or tags.get("building:facade:material")
            or tags.get("building:material")):
        return None
    category = learner.predict("facade", feature, latitude, longitude, group)
    if category in _MAPPED_CLASSES.values() and category != baseline:
        return {"mode": "shadow", "native": baseline, "candidate": category}
    return None
