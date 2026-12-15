set -eu
cd /opt/tracknet/maps/tiles
test ! -e ukraine.mbtiles
while ! test -s ../ukraine.sha256; do
  screen -ls | grep -q "[.]kvk-pbf" || { echo "Ukraine download interrupted"; exit 1; }
  sleep 20
done
while screen -ls | grep -q "[.]kvk-aux"; do sleep 20; done
(cd .. && sha256sum -c ukraine.sha256)
echo "Building fresh Ukraine tiles"
nice -n 10 java -XX:ActiveProcessorCount=4 -Xmx7g -jar planetiler.jar --area=ukraine --osm-path=../ukraine.osm.pbf --threads=4 --download --http-timeout=120s --languages=uk,en --output=ukraine-build.mbtiles
python3 - <<\PY
import sqlite3,math
db=sqlite3.connect("file:ukraine-build.mbtiles?mode=ro",uri=True)
m=dict(db.execute("select name,value from metadata"))
assert m["format"]=="pbf" and int(m["maxzoom"])>=14,m["format"]
print(m["bounds"],m["maxzoom"])
for lat,lon in [(50.45,30.52),(49.84,24.03),(46.48,30.73),(49.99,36.23),(48.46,35.05)]:
 z=12
 x=int((lon+180)/360*2**z)
 y=int((1-math.asinh(math.tan(math.radians(lat)))/math.pi)*2**(z-1))
 assert db.execute("select length(tile_data) from tiles where zoom_level=? and tile_column=? and tile_row=?",(z,x,2**z-1-y)).fetchone()[0]>0
assert db.execute("pragma quick_check").fetchone()==("ok",)
db.close()
PY
chmod 644 ukraine-build.mbtiles
mv -n ukraine-build.mbtiles ukraine.mbtiles
echo "Ukraine verified and ready"
