# Real inference fixtures (test APK only)

`vehicle-bus.jpg` is the public `bus.jpg` example from the Ultralytics repository:
https://github.com/ultralytics/ultralytics/blob/main/ultralytics/assets/bus.jpg

It is included only in the instrumentation test APK. The production app never loads this image.
The test checks actual protected-model inference and color enrichment on the connected Android device.
It does not inject synthetic results into the production camera screen or store camera images.

`iran-plate.jpg` is a crop (28,252,228,306) from the published IR-LPR
`license-plate.jpg` illustration, https://github.com/mut-deep/IR-LPR . The
authors' GPL-3.0 license is included as `IR-LPR-LICENSE.txt`. This tests Persian OCR.

`iran-car.jpg` is a crop (180,180,730,600) from the public `files/11.png` sample:
https://github.com/barzansaeedpour/ANPR-YOLOv8/blob/main/files/11.png . Its MIT
license is included as `ANPR-YOLOv8-LICENSE.txt`. The source includes an existing
annotation above the left car's plate; glyphs are untouched. The test verifies
actual primary detection, plate localization, repeated OCR, same-car geometry,
and the code+letter lookup resolving to Sanandaj. No result or image is injected
into the production application.

Reproduce with `python tools/prepare_plate_test_fixture.py` (requests, Pillow).
