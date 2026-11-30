"""Compile facts from numbered address entries of a National Register district nomination.
Only factual attributes ship. Source photos and nomination text stay outside the game.
"""
import json,re,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).with_name("InventoryPDF")))
from pypdf import PdfReader
NUM={v:i for i,v in enumerate("zero one two three four five six seven eight nine ten eleven twelve".split())}
def count(text,unit):
    m=re.search(r"\b("+ "|".join(NUM)+r"|\d+)[- ]"+unit+r"\b",text)
    return (NUM[m[1]] if m[1] in NUM else int(m[1])) if m else None
def extract(pdf):
    out=[]
    for page in PdfReader(pdf).pages:
        body=page.extract_text().replace("\xad","").replace("­","")
        # Keep record limits local to the page; never borrow attributes from a neighbour.
        entries=list(re.finditer(r"(?m)^\s*(\d+)\.\s+(\d+(?:\s*[-–]\s*\d+)*)\s+([A-Z][A-Za-z ]+? (?:Street|Avenue|Road|Lane))\b",body))
        for i,m in enumerate(entries):
            end=entries[i+1].start() if i+1<len(entries) else len(body)
            desc=" ".join(body[m.end():end].lower().split()).split("see continuation")[0]
            lead=re.split(r"\b(?:addition|similar in appearance|originally)\b",desc)[0]
            fields={}
            for k,unit in (("bays","bay"),("levels","stor(?:y|ies)")):
                value=count(lead,unit)
                if value and value<=18:fields[k]=value
            if re.search(r"segmental(?:ly)?[ -]arch",desc):fields["head"]="segmental"
            if "three-part upper" in desc:fields["group"]=3
            if "six over one" in desc:fields["sash"]="6/1"
            if "completely covered with formstone" in desc and "only its cornice" in desc:
                fields["coveredUpper"]=True
            for needle,material in (("formstone","formedstone"),("stucco","stucco"),("brick","pressedbrick")):
                if needle in lead:fields["material"]=material;break
            # Require the survey to name both fabric and an entrance. Only place
            # this unlocated description on a frontage with a single shop.
            for sentence in re.split(r"[.;]",lead):
                if re.search(r"\b(?:formerly|removed|missing|proposed|without|rear|side|had|no longer)\b",sentence):continue
                if re.search(r"\b(?:canvas|fabric|cloth) awning (?:over|above|shelters|covers) (?:the |its |a )?(?:main |front |shop )?(?:doorway|entrance|door)\b",sentence):
                    fields["cloth"]=[dict(scope="door",singleOnly=True,style="straight",fabric="canvasflax",
                                          basis="text records fabric over entrance; hue and dimensions inferred")]
            if "cornice" in desc or "corbeled" in desc:fields["cornice"]="corbel" if "corbel" in desc else "projecting"
            out.append(dict(numbers=list(map(int,re.findall(r"\d+",m[2]))),street=m[3].strip(),page=page.page_number+1,facts=fields))
    return out

def property_facts(pdf):
    # Use the descriptive section, not application/proposal pages. Facts are
    # additive and must be joined to the registered street and property first.
    facts={}
    for page in PdfReader(pdf).pages[:12]:
        text=" ".join(page.extract_text().lower().split())
        if "proposed" in text or "description" not in text:continue
        if re.search(r"two recessed entrances on (?:each|either) side of a centrally located door",text):
            facts.update(pairedShopEntries=True,entryBasisPage=page.page_number+1)
        if "five-course common bond" in text:facts["bond"]="five-course common"
        if "four evenly spaced window openings" in text:facts["bays"]=4
        if "brick knee wall" in text:facts["bulkhead"]="brick"
        if "green tile" in text and "short sloping" in text:facts["tileBrow"]=True
    return facts
if __name__=="__main__":
    fn=property_facts if "--property" in sys.argv[3:] else extract
    Path(sys.argv[2]).write_text(json.dumps(fn(sys.argv[1])),encoding="utf8")
