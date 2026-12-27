"""CPU reference check; decrypted models stay in memory and plate text is never logged.

Android instrumentation remains the check for the production Kotlin/native path.
"""
import json
from pathlib import Path
import cv2
import numpy as np
import onnxruntime as ort
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
from cryptography.hazmat.primitives.padding import PKCS7
from model_access import read_parent_model_key


def iou(a, b):
    overlap = max(0, min(a[2], b[2])-max(a[0], b[0])) * max(0, min(a[3], b[3])-max(a[1], b[1]))
    return overlap / max(1e-8, (a[2]-a[0])*(a[3]-a[1])+(b[2]-b[0])*(b[3]-b[1])-overlap)


def decode(output, cutoff, threshold):
    rows = output[0].T
    candidates = []
    for row in rows:
        class_id = int(np.argmax(row[4:])); score = float(row[4+class_id])
        if score < cutoff:
            continue
        cx, cy, width, height = row[:4]
        candidates.append(([float(cx-width/2), float(cy-height/2), float(cx+width/2), float(cy+height/2)], score, class_id))
    kept = []
    for box in sorted(candidates, key=lambda x:x[1], reverse=True)[:256]:
        if all(iou(box[0],other[0]) <= threshold for other in kept):
            kept.append(box)
    return kept


def main():
    project = Path(__file__).resolve().parents[1]
    assets = project / "app/src/main/assets/models"
    catalog = json.loads((assets / "catalog.json").read_text(encoding="utf-8"))
    key = read_parent_model_key(project.parents[1])
    sessions = {}
    for model_id in ("plate-detector-lite", "plate-ocr-fa-lite"):
        spec = next(x for x in catalog["models"] if x["id"] == model_id)
        package = (assets / spec["file"]).read_bytes()
        assert package[:8] == b"HSHM0001"
        decryptor = Cipher(algorithms.AES(key), modes.CBC(package[8:24])).decryptor()
        padded = decryptor.update(package[24:]) + decryptor.finalize()
        unpadder = PKCS7(128).unpadder()
        model = unpadder.update(padded) + unpadder.finalize()
        options = ort.SessionOptions(); options.intra_op_num_threads=1; options.inter_op_num_threads=1
        options.add_session_config_entry("session.intra_op.allow_spinning", "0")
        sessions[model_id] = (ort.InferenceSession(model,options,providers=["CPUExecutionProvider"]),spec)
        del model, padded, decryptor, unpadder
    del key
    def run(model_id, image):
        session,spec = sessions[model_id]
        h,w = spec["input"]["shape"][2:]
        rgb = cv2.cvtColor(cv2.resize(image,(w,h),interpolation=cv2.INTER_LINEAR),cv2.COLOR_BGR2RGB)
        return session.run(None,{spec["input"]["name"]: np.ascontiguousarray(rgb.transpose(2,0,1)[None], dtype=np.float32)/255})[0]
    labels = json.loads((assets / "SH_ocr_fa_107_105.labels.json").read_text(encoding="utf-8"))
    expected = {"iran-plate.jpg":"44ط47118", "iran-car.jpg":"32ج97151"}
    results = {}
    for name in expected:
        image = cv2.imread(str(project / "app/src/androidTest/assets" / name))
        if name == "iran-car.jpg":
            candidates = decode(run("plate-detector-lite", image),.4,.45)
            assert candidates, "No plate localized in reference car"
            box = candidates[0][0]
            height,width = image.shape[:2]
            left,top,right,bottom = np.array(box) * [width/416,height/352,width/416,height/352]
            dx=(right-left)*.02; dy=(bottom-top)*.02
            image = image[max(0,int(np.floor(top-dy))):min(height,int(np.ceil(bottom+dy))),
                          max(0,int(np.floor(left-dx))):min(width,int(np.ceil(right+dx)))]
        if name == "iran-car.jpg":
            cv2.imwrite(str(project / "artifacts/reports/plate-research/localized-reference.jpg"),image)
        glyphs = decode(run("plate-ocr-fa-lite",image),.45,.5)
        def fragment(candidate, letter):
            a,b=candidate[0],letter[0]
            return candidate[2] == 0 and labels[letter[2]] and labels[letter[2]] not in "۰۱۲۳۴۵۶۷۸۹" and candidate[1] <= letter[1] and \
                (a[2]-a[0])*(a[3]-a[1]) <= (b[2]-b[0])*(b[3]-b[1])*.5 and a[3]-a[1] <= (b[3]-b[1])*.6 and \
                a[0]>=b[0] and a[1]>=b[1] and a[2]<=b[2] and a[3]<=b[3]
        glyphs=[candidate for candidate in glyphs if not any(fragment(candidate,letter) for letter in glyphs)]
        glyphs.sort(key=lambda x:x[0][0]+x[0][2])
        reading = "".join(labels[x[2]] or "?" for x in glyphs)
        reading = reading.translate(str.maketrans("۰۱۲۳۴۵۶۷۸۹","0123456789"))
        minimum = min((x[1] for x in glyphs),default=0)
        mean = float(np.mean([x[1] for x in glyphs])) if glyphs else 0
        results[name] = {"glyphCount":len(glyphs),"matchesPublishedReference":reading == expected[name],
                         "minimumConfidence":round(minimum,4),"meanConfidence":round(mean,4)}
    report = project / "artifacts/reports/plate-cpu-reference.json"
    report.write_text(json.dumps({"device":"host CPU", "results":results},indent=2)+"\n",encoding="utf-8")
    print(json.dumps(results,ensure_ascii=True))
    assert all(r["matchesPublishedReference"] and r["glyphCount"] == 8 and r["meanConfidence"] >= .65 for r in results.values()), "Reference recognition failed"


if __name__ == "__main__":
    main()
