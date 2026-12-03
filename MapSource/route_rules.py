"""Evaluate OSM motorcar restrictions on a closed sequence of directed edges."""
from collections import defaultdict

class Restrictions:
    def __init__(self,xml,*,conservative=False):
        self.starts=defaultdict(list)
        for rel in xml.findall("relation"):
            tags={t.get("k"):t.get("v","") for t in rel.findall("tag")}
            if tags.get("type")!="restriction":continue
            if {"motorcar","motor_vehicle","vehicle"}.intersection(tags.get("except","").replace(" ","").split(";")):continue
            keys=("restriction:motorcar","restriction:motor_vehicle","restriction")
            rule=next((tags[k] for k in keys if k in tags),"")
            rules=[rule] if rule.startswith(("no_","only_")) else []
            if conservative:
                # Ambient trips have no time/weather policy. Apply all mapped
                # conditional restrictions so they never use a conditional turn.
                for key in keys:
                    for clause in tags.get(key+":conditional","").split(";"):
                        conditional=clause.partition("@")[0].strip()
                        if conditional.startswith(("no_","only_")) and conditional not in rules:
                            rules.append(conditional)
            if not rules:continue
            members=rel.findall("member")
            by=lambda role,kind:[m.get("ref") for m in members if m.get("role")==role and m.get("type")==kind]
            via=by("via","way");nodes=by("via","node");targets=set(by("to","way"))
            if not targets or not (via or len(nodes)==1):continue
            for origin in by("from","way"):
                for rule in rules:
                    self.starts[origin].append((rule,nodes[0] if nodes else None,via,targets))

    def permits(self,loop,edgeways):
        count=len(loop)
        routes=[edgeways[a,b] for a,b in zip(loop,loop[1:]+loop[:1])]
        for i,road in enumerate(routes):
            for rule,node,via,targets in self.starts.get(road,()):
                j=(i+1)%count
                if node is not None and loop[j]!=node:continue
                if via:
                    if routes[j]!=via[0]:continue
                    for required in via:
                        if routes[j]!=required:
                            if rule.startswith("only_"):return False
                            break
                        while routes[j]==required and j!=i:j=(j+1)%count
                    else:
                        if (routes[j] in targets)==rule.startswith("no_"):return False
                    continue
                matched=routes[j] in targets
                if road==routes[j] and rule.endswith("u_turn"):
                    matched=loop[i]==loop[(j+1)%count]
                if matched==rule.startswith("no_"):return False
        return True
