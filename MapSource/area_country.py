"""Map-unit boundaries from Natural Earth (public domain), for coordinate entry."""
import gzip
import json
from pathlib import Path
from shapely.geometry import Point,shape

LEFT=set("AG AI AU BS BD BB BM BT BW BN KY CX CC CK CY DM SZ FK FJ GD GG GY HK IN ID IE IM JM JP JE KE KI LS MO MW MY MV MT MU MS MZ NA NR NP NZ NU NF PK PG PN KN LC VC WS SC SG SB ZA LK SR TZ TH TL TK TO TT TC TV UG GB VG VI ZM ZW SH GS IO".split())

def country(config):
    code=(config.get("countryCode") or "").upper()
    if len(code)==2:return code
    point=Point(config["longitude"],config["latitude"])
    data=json.loads(gzip.decompress(Path(__file__).with_name("country-areas.json.gz").read_bytes()))
    nearest=(.025,"")
    for code,parts in data["countries"].items():
        for part in parts:
            geom=shape(part)
            if geom.covers(point):return code
            nearest=min(nearest,(geom.distance(point),code))
    return nearest[1]


def us_road_markings(config):
    """The two built-in districts are Frederick and Manhattan."""
    if config is None:
        return True
    return country(config) in {"US", "AS", "GU", "MP", "PR", "UM", "VI"}
