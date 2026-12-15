set -eu
cd /opt/tracknet/maps/tiles
curl -fsSL --retry 3 https://github.com/onthegomap/planetiler/releases/download/v0.10.2/planetiler.jar -o planetiler.part
echo "f310bd0413e2e4512b27f4046d418664e8e1d3bf31603c2a70e23de06c167e4d  planetiler.part" | sha256sum -c -
mv -n planetiler.part planetiler.jar
java -Xmx1g -jar planetiler.jar --help > help.txt 2>&1
