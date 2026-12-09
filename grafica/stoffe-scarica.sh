#!/bin/bash
# Texture libere (CC0) per i vestiti medievali: Poly Haven e ambientCG.
D=/c/precursori/asset-esterni/stoffe
mkdir -p "$D"
for t in hessian_230 rough_linen poly_wool_herringbone knitted_fleece brown_leather fabric_leather_02 cotton_jersey; do
  json=$(curl -s "https://api.polyhaven.com/files/$t")
  urls=$(echo "$json" | grep -oE 'https://dl\.polyhaven\.org/file/ph-assets/Textures/jpg/2k/[^"]+_(diff|nor_gl|rough|arm)_2k\.jpg' | sort -u)
  if [ -z "$urls" ]; then echo "MANCA $t"; continue; fi
  mkdir -p "$D/$t"
  for u in $urls; do curl -s -o "$D/$t/$(basename "$u")" "$u" || echo "ERRORE $u"; done
  echo "ok $t ($(echo "$urls" | wc -l) file)"
done
for a in Chainmail001 Chainmail002 Chainmail004 Leather014 Leather033A Fabric061 Fabric066; do
  mkdir -p "$D/$a"
  curl -sL -o "$D/$a.zip" "https://ambientcg.com/get?file=${a}_2K-JPG.zip" && unzip -oq "$D/$a.zip" -d "$D/$a" && rm "$D/$a.zip" && echo "ok $a ($(ls "$D/$a" | wc -l) file)" || echo "ERRORE $a"
done
du -sh "$D"
