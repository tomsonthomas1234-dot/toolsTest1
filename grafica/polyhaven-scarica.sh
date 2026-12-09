#!/bin/bash
# Scarica da Poly Haven (CC0) i modelli e le texture per la prova di stile.
set -u
D=/c/precursori/asset-esterni/polyhaven
mkdir -p "$D/modelli" "$D/texture"
MODELLI="fir_tree_01 pine_tree_01 tree_small_02 fern_02 shrub_01 shrub_02 shrub_03 shrub_04 boulder_01 rock_moss_set_01 rock_moss_set_02 namaqualand_boulder_02 tree_stump_01 dead_tree_trunk grass_medium_01 grass_medium_02 moss_01 stone_fire_pit wooden_barrels_01 wooden_crate_01 pine_sapling_medium"
TEXTURE="forest_ground_04 forrest_ground_01 grass_path_2 brown_mud_leaves_01 rocky_terrain_02 coast_sand_01 aerial_grass_rock dry_ground_01 gray_rocks bark_brown_02 wood_planks_grey thatch_roof_angled"
for m in $MODELLI; do
  json=$(curl -s "https://api.polyhaven.com/files/$m")
  urls=$(echo "$json" | grep -oE 'https://dl\.polyhaven\.org/file/ph-assets/Models/(fbx/2k/[^"]+\.fbx|(jpg|png)/2k/[^"]+_(diff|nor_gl|arm|rough|alpha|opacity)_2k\.(jpg|png))' | sort -u)
  if [ -z "$urls" ]; then echo "MANCA modello $m"; continue; fi
  mkdir -p "$D/modelli/$m"
  for u in $urls; do
    case "$u" in */fbx/*) out="$D/modelli/$m/$(basename "$u")";; *) mkdir -p "$D/modelli/$m/textures"; out="$D/modelli/$m/textures/$(basename "$u")";; esac
    curl -s -o "$out" "$u" || echo "ERRORE $u"
  done
  echo "ok modello $m ($(echo "$urls" | wc -l) file)"
done
for t in $TEXTURE; do
  json=$(curl -s "https://api.polyhaven.com/files/$t")
  urls=$(echo "$json" | grep -oE 'https://dl\.polyhaven\.org/file/ph-assets/Textures/jpg/2k/[^"]+_(diff|nor_gl|rough|arm|disp)_2k\.jpg' | sort -u)
  if [ -z "$urls" ]; then echo "MANCA texture $t"; continue; fi
  mkdir -p "$D/texture/$t"
  for u in $urls; do curl -s -o "$D/texture/$t/$(basename "$u")" "$u" || echo "ERRORE $u"; done
  echo "ok texture $t ($(echo "$urls" | wc -l) file)"
done
du -sh "$D"
