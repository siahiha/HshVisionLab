"""Build an offline code+letter factual lookup, retaining shared/uncertain place assignments."""
import argparse
import hashlib
from html.parser import HTMLParser
import json
from pathlib import Path
import re

SOURCE = "https://www.pedal.ir/training/21445-iran-vehicle-registration-plates-list/"
LETTERS = "بجدسصطقلمنوهی"
PROVINCES = ["تهران", "البرز", "خراسان رضوی", "اصفهان", "فارس", "مازندران", "خوزستان", "آذربایجان شرقی",
             "آذربایجان غربی", "کرمان", "گیلان", "سیستان و بلوچستان", "کرمانشاه", "گلستان", "هرمزگان", "بوشهر",
             "لرستان", "کردستان", "همدان", "زنجان", "مرکزی", "اردبیل", "قم", "قزوین", "سمنان", "یزد", "ایلام",
             "چهارمحال و بختیاری", "کهگیلویه و بویراحمد", "خراسان شمالی", "خراسان جنوبی"]


def normalize(text):
    return text.translate(str.maketrans("۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩يكھ", "01234567890123456789یکه")).replace("\u200c", " ").replace("\u200d", "").strip()


class Tables(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.tables = []; self.table = None; self.row = None; self.cell = None
        self.heading = ""; self.in_heading = False

    def handle_starttag(self, tag, attrs):
        if tag in ("h2", "h3", "h4"): self.in_heading = True; self.heading = ""
        if tag == "table": self.table = {"heading": self.heading, "rows": []}; self.tables.append(self.table)
        if tag == "tr" and self.table is not None: self.row = []; self.table["rows"].append(self.row)
        if tag in ("td", "th") and self.row is not None: self.cell = []; self.row.append(self.cell)
        if tag in ("br", "p") and self.cell is not None: self.cell.append(" / ")

    def handle_data(self, data):
        if self.in_heading: self.heading += data
        if self.cell is not None: self.cell.append(data)

    def handle_endtag(self, tag):
        if tag in ("h2", "h3", "h4"): self.in_heading = False
        if tag in ("td", "th"): self.cell = None
        if tag == "tr": self.row = None
        if tag == "table": self.table = None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--html", type=Path, help="Use an already downloaded source snapshot")
    args = parser.parse_args()
    project = Path(__file__).resolve().parents[1]
    if args.html:
        raw = args.html.read_bytes()
    else:
        import requests
        response = requests.get(SOURCE, timeout=30); response.raise_for_status(); raw = response.content
    tables = Tables(); tables.feed(raw.decode("utf-8-sig"))
    assert len(tables.tables) == 33, "Source table layout changed; review before importing."
    lookup = {}
    for province, table in zip(PROVINCES, tables.tables[2:]):
        assert normalize(province) in normalize(table["heading"]), "Province table order changed."
        for row in table["rows"]:
            if len(row) != 2: continue
            area, description = [normalize(" ".join(cell)) for cell in row]
            if area == "شهرستان": continue
            area = re.sub(r"\([^)]*\)", "", area)
            places = [re.sub(r"\s+", " ", name).strip() for name in re.split(r"[/،,:]", area)]
            places = [name for name in places if name]
            codes = list(re.finditer(r"(?<!\d)\d{2}(?!\d)", description))
            for index, code_match in enumerate(codes):
                code = code_match.group()
                segment = description[code_match.end(): codes[index + 1].start() if index + 1 < len(codes) else len(description)]
                if "تمام حروف" in segment or "همه حروف" in segment:
                    letters = list(LETTERS)
                else:
                    letters = re.findall(r"(?:^|[\s/،,])([" + LETTERS + r"])(?=$|[\s*()،,/])", segment)
                    if not letters and province == "تهران" and places == ["تهران"] and int(code) in (11,22,33,44,55,66,77,88,99,10,20,40,50,60):
                        letters = list(LETTERS)
                for letter in letters:
                    entry = lookup.setdefault((code, letter), {"code": code, "letter": letter, "places": [], "uncertain": False})
                    entry["uncertain"] |= "*" in segment
                    for place in places:
                        candidate = {"province": province, "area": place}
                        if candidate not in entry["places"]: entry["places"].append(candidate)
    assert len(lookup) >= 500, "Too few assignments; review source parser."
    assert lookup[("11", "ب")]["places"] == [{"province": "تهران", "area": "تهران"}]
    assert any(p["area"] == "رشت" for p in lookup[("46", "ب")]["places"])
    output = project / "app/src/main/assets/plates/issuing-places.json"
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps({"schemaVersion": 1, "reviewedOn": "2026-12-09", "source": SOURCE,
        "sourceSha256": hashlib.sha256(raw).hexdigest(), "entries": sorted(lookup.values(), key=lambda item: (item["code"], item["letter"]))},
        ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Offline issuing-place entries: {len(lookup)}; shared assignments preserved.")


if __name__ == "__main__":
    main()
