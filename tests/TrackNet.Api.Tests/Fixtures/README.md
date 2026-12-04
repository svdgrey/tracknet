# Stops and trip reports Java reference

`legacy-stop-java.json` contains 100 deterministic tracks and expected results produced by executing the original `MobileLegend` and `LegendStep` Java classes, not a reimplementation in the tests. The seed is 20261203. Samples cover speeds 0/4/5/10/30/60, zero-length intervals, 59/60/61 and 299/300/301 second boundaries, and hour/day GPS gaps.

The fixture also includes each trip's begin/end, mileage, integer average speed and first/last point indices for combined and summary reports. The preparation script copies those two classes from the old checkout and removes only Jackson annotations/imports. A minimal `Position` adapter exposes their existing getters. Source SHA-256 after UTF-8 newline normalization:

- MobileLegend.java: `5f157f0697c06ad8d4ef9fd95f43b74249e9ad158c33d14da6d2bca356ea2849`
- LegendStep.java: `89f802933b83ee2e479dafb8824cfccaab545e42f13642d39016560d085ee901`

From the repository root (PowerShell, JDK available):

```powershell
python tests/TrackNet.Api.Tests/Fixtures/prepare-legacy-stop-oracle.py
javac -encoding UTF-8 -d .local/legacy-stop-oracle/classes .local/legacy-stop-oracle/Position.java .local/legacy-stop-oracle/LegendStep.java .local/legacy-stop-oracle/MobileLegend.java .local/legacy-stop-oracle/Oracle.java
java '-Duser.timezone=UTC' -cp .local/legacy-stop-oracle/classes Oracle | Set-Content -Encoding utf8 tests/TrackNet.Api.Tests/Fixtures/legacy-stop-java.json
```

The optional first Python argument is the old checkout's `backend/src/main/java/com/vitex/tracknet` directory. CI consumes the fixture and does not require Java or the old checkout.

The XLS layout reference is the user-supplied `vehicles-period-trip-stops-report.xls`: Arial 12 pt bold titles, 8 pt summary/header cells, 10 pt period/footer, original B:S column widths, merges and row heights. The N:Q field contains a native Google Maps hyperlink after house number and before duration; street (J:L) and house number (M) are narrower as requested. Detail rows use the original Jasper template's 20 pt height and separate city/road/house fields. Each selected vehicle gets its own sheet so metadata and stop rows cannot be mixed.
