set -eu
cd /opt/tracknet/maps
test ! -e ukraine.osm.pbf
url=https://download.geofabrik.de/europe/ukraine/ukraine-latest.osm.pbf
curl --retry 3 -fsSL "$url.md5" -o ukraine.md5
curl --retry 3 -fsSL "$url" -o ukraine.part
echo "$(cut -c1-32 ukraine.md5)  ukraine.part" | md5sum -c -
mv -n ukraine.part ukraine.osm.pbf
sha256sum ukraine.osm.pbf > ukraine.sha256
