# Grafica: la strada a costo zero

Decisa con Tommaso il 9 dicembre, dopo la scena di prova: niente più forme a
blocchi né pacchetti low-poly. Si punta a una grafica liscia e realistica, al
livello di Mount & Blade Warband come minimo, **senza spendere**: solo asset
gratuiti e liberi, più quello che si genera e si modella qui con Blender.

La scena che lo dimostra è `Assets/Editor/ProvaStile.cs` nel client
(menu o batch `-executeMethod ProvaStile.Prepara`, poi `ProvaStile.Foto`):
una radura con alberi, rocce, fuoco, contadino, popolana e soldato armato.
Foto in `tools/logs/screenshot/provastile-*.png`.

## Da dove viene ogni cosa

| cosa | fonte | licenza | dove sta |
|---|---|---|---|
| texture del suolo, rocce, cespugli, erba, legno, barili | Poly Haven | CC0 | `asset-esterni/polyhaven` |
| stoffe, cuoio, maglia di ferro | Poly Haven e ambientCG | CC0 | `asset-esterni/stoffe` |
| corpi, pelle, capelli, occhi, vestiti di base | MakeHuman (MPFB 2.0.18 in Blender) | CC0 | `asset-esterni/mpfb` |
| animazioni | Mixamo (serve l'account di Tommaso: le scarica il coordinatore) | gratuite, uso nei giochi permesso | `asset-esterni/mixamo` |
| alberi | Sapling Tree Gen (Blender) | i modelli sono nostri; **corteccia e foglie del pacchetto sono GPL-3**: da cambiare prima di distribuire il gioco | `asset-esterni/sapling` |
| spada e scudo | modellati qui (`armi.py`) | nostri | `asset-esterni/mpfb/uscita/armi` |

Gli asset non stanno in git (circa 3 GB). Quelli pronti per Unity stanno in
`C:\precursori\asset-esterni\unity\ProvaStile`; `collega-asset.ps1` li
collega in `Assets/ProvaStile` del client.

Blender portatile: `C:\precursori\strumenti\blender-5.2.5-windows-x64\blender.exe`
(con MPFB e Sapling già installati nella sua cartella `portable`).

## Gli script

- `crea_personaggio.py` — un personaggio MakeHuman con scheletro `mixamo_unity`, pronto per Unity.
  `blender -b --python crea_personaggio.py -- <uscita> <nome> <sesso 0..1> <pelle> <capelli> x <stile>`
  con stile `contadino`, `popolana` o `soldato` (vedi `medioevo.STILI`). Toglie la pelle sotto i
  vestiti: **niente pezzi di corpo che bucano i vestiti**.
- `medioevo.py` — rende medievali i vestiti di MakeHuman: ogni pezzo (camicia, pantaloni...) prende
  una stoffa ripetuta sulla sua UV tenendo le pieghe originali; `allunga` fa di una camicia una tunica
  o di una gonna corta una gonna lunga; `fascia` ritaglia cinture e gambali dal vestito sotto (stessi
  pesi, si muovono con lui); `metallo` scrive la mappa per la maglia di ferro lucida.
- `armi.py` — spada e scudo tondo. In Unity `ProvaStile.Arma` li aggancia alle ossa della mano e
  dell'avambraccio guardando la posa.
- `armi_gioco.py` — le armi del gioco (G16c1): spada di pietra e di ferro, lancia di legno e di ferro,
  bastone, arco e scudo tondo, un FBX per arma con un oggetto per materiale (`acciaio`, `ferro`, `cuoio`,
  `legno`, `corteccia`, `corda`, `pietra`). Origine nella presa, punta verso +Z, filo (pancia dell'arco,
  faccia dello scudo) verso +X; i vuoti `punta` e `fronte` portano la convenzione fino a Unity.
  `blender -b --python armi_gioco.py -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Armi`.
  Le legge `ArmiBuilder.cs` (da `GiocatoreBuilder`), che le appende alle ossa della mano di ogni corpo.
- `genera_albero.py` — un albero Sapling a risoluzione da gioco (70-105 mila triangoli, foglie ritagliate).
  `blender -b --python genera_albero.py -- <preset> <seme> <uscita> <nome> <foglie>`.
- `lod_albero.py` — dal `.blend` di un albero Sapling fa tre livelli di dettaglio (tronco decimato e
  potato, una foglia su 3 e su 8 ingrandite) in un FBX con `tronco_0`, `foglie_0`, ... dritto per Unity.
  `blender -b --python lod_albero.py -- <albero.blend> <uscita.fbx>`. Lo usa `NodiBuilder.cs` (G14a): le
  uscite stanno accanto agli alberi, `asset-esterni/unity/ProvaStile/Alberi/<nome>_lod.fbx`.
- `lod_modello.py` — livelli di dettaglio col Decimate per un modello solido di Poly Haven che non li ha
  (il ceppo `tree_stump_01`, 41 mila triangoli). `blender -b --python lod_modello.py -- <entrata.fbx> <uscita.fbx> 6000,2000,700`.
  Un quarto argomento facoltativo dice quali oggetti tenere (G14b): una roccia di un set
  (`rock_moss_set_01_rock04`), il livello più ricco di un modello che ha già i suoi LOD
  (`boulder_01_LOD0`), o più sassi uniti come stanno nel set (il pietrisco:
  `rock_moss_set_02_rock08,rock_moss_set_02_rock09,rock_moss_set_02_rock12`). Le uscite delle pietre
  stanno accanto ai modelli, `<modello>/<nome>_lod.fbx`; le usa `NodiBuilder.BatchPietre`. Conti usati:
  rocce 6000,2000,700, pietrisco 4000,1400,450. Per i cespugli (G14c) ogni variante di `shrub_02`
  (`shrub_02_a_LOD0` ... `_d_LOD0`) a 2500,900 in `shrub_02/shrub_02_<x>_lod.fbx`; li legge
  `ErbaBuilder.BatchCespugli` (solo `modello_0`).
- `giocatore.py` — il corpo del giocatore (G15b): dal `.blend` del contadino stacca la tunica dai calzoni
  (due materiali, si tinge solo la tunica), fa seguire alla gonna anche le cosce, toglie i calzoni coperti
  e alleggerisce corpo, scarpe e capelli col Decimate fino al conto voluto.
  `blender -b <contadino.blend> --python giocatore.py -- <uscita> giocatore_m 15000`. Lo usa `GiocatoreBuilder.cs`.
  Dalla popolana fa la donna (G15c2a): camicia da tingere e gonna lunga staccate, la gonna segue l'osso della
  coscia del suo lato, gli stinchi sotto la gonna tolti.
  `blender -b <popolana.blend> --python giocatore.py -- <uscita> giocatore_f 15000`.
- `strutture.py` — le strutture (G7a, G7b): palizzata, banco e baule con tronchi tondi (corteccia
  `bark_brown_02`), assi smussate (`wood_planks_grey`), ferro e corda; la fornace di pietra a cupola
  (`gray_rocks`) con la bocca, la camera annerita e la brace; l'orto (`brown_mud_leaves_01`) in tre FBX, uno
  per stato (`orto_vuoto`, `orto_cresce`, `orto_pronto`). Un FBX per struttura, un oggetto per materiale
  (`corteccia`, `legno`, `ferro`, `corda`, `pietra`, `terra`, `fuliggine`, `brace`, `foglia`, `cavolo`), UV in
  metri. `blender -b --python strutture.py -- <uscita>`, uscita
  `asset-esterni/unity/ProvaStile/Generati/Strutture`; li legge `StruttureBuilder.cs`.
  Fa anche il falò (G9d4, `falo.fbx`): cerchio di dodici sassi largo 1,1 m, cenere e carbone a raso terra, brace
  in mezzo e cinque ciocchi a stella con la punta carbonizzata che brilla; alto 0,3 m e aperto in mezzo, perché le
  fiamme sono le particelle di `FuocoFx` e il modello non le deve coprire. Rotondo e senza catasta di lato, così il
  centro dei suoi limiti è il centro del fuoco (`FuocoFx.Ingombro`). Dopo i nomi della cartella si possono dare le
  sole strutture da rifare: `blender -b --python strutture.py -- <uscita> falo`.
- `armature.py` — le armature del busto (G16a): giubba di cuoio, cotta di ferro e corazza d'osso fatte dalla
  tunica del giocatore (dalla camicia per la donna) tagliata, spianata e spinta in fuori, con gli stessi pesi e una
  cintura sopra; l'osso ha quattro lamine sul petto. Texture 1K in `<nome>_textures`, uscita `<nome>_armature.fbx`
  (scheletro più un oggetto per tipo, `<nome>.armatura_Body_<tipo>`).
  `blender -b <giocatore_m.blend> --python armature.py -- <uscita> giocatore_m`. Lo legge `GiocatoreBuilder.cs`.
  Fa anche testa e gambe (G16b): cappuccio, camaglio col coppo e cappuccio d'osso; stivali dalle scarpe e,
  sull'uomo, gambali sopra le fasce. Escono come `<nome>.armatura_Head_<tipo>` e `_Legs_<tipo>`. L'uscita va
  data col percorso intero (con `.` le texture finiscono altrove e il giro si ferma).
- `lupo.py` — il lupo (G17a): scheletro dal metarig Rigify del lupo (33 ossa), corpo a tubi fusi col Remesh,
  pelo cotto in texture 1K con normal map, ciuffi a carte, collare a parte, clip Idle, Walk, Run, Attack, Death.
  `blender -b --python lupo.py -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Animali [cartella foto]`.
  Con `--cane` fa il cane (G17b1, `cane.fbx`): stesso scheletro e stesse clip, tutto scalato a 0,8, orecchie
  cadenti, coda alzata, pelo corto fulvo e bianco, niente ciuffi. Li legge `AnimaliBuilder.cs` (prefab Wolf,
  TameWolf, FriendlyWolf e Dog); foto e controlli in `AnimaliScreenshot.cs`.
- `suini.py` — cinghiale, cinghiale domestico e maiale (G17b2): lo stesso metodo del lupo (tubi fusi col Remesh,
  pelo cotto 1K con normal map, stesse 33 ossa coi nomi del lupo e stesse clip), misure da suino scritte a mano
  (zampe corte, testa a cuneo col disco del grugno). Ogni misura ha il valore del cinghiale e del maiale, il
  domestico sta in mezzo. Il cinghiale ha la cresta di setole e le zanne (oggetto `zanne_LOD0`), il domestico le
  ha corte, il maiale ha il ricciolo della coda e gli orecchi a lembo.
  `blender -b --python suini.py -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Animali [cartella foto] --tipo=cinghiale`
  (oppure `--tipo=domestico`, `--tipo=maiale`); escono `cinghiale.fbx`, `cinghiale_domestico.fbx`, `maiale.fbx`.
  Li legge `AnimaliBuilder.cs` (prefab Boar, DomesticBoar, Pig).
- `cervo.py` — il cervo nobile (G17b3): lo stesso metodo (tubi fusi, pelo cotto 1K con normal map, stesse 33 ossa
  coi nomi del lupo e stesse clip), misure da cervo scritte a mano (il metarig del cavallo letto solo per controllo):
  zampe lunghe, collo e testa come tubi a parte, specchio chiaro sulla groppa. Le corna sono un oggetto rigido sulla
  testa in due livelli (`corna_LOD0`, `corna_LOD1`), rami a sezioni tonde con la UV lungo il ramo e una texture
  piccola fatta dallo script (`cervo_corna.png`, 64x256: scanalature, punte d'avorio). La discesa della morte si
  misura da sola (il corpo appoggiato a terra all'ultimo fotogramma).
  `blender -b --python cervo.py -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Animali [cartella foto]`;
  esce `cervo.fbx`, lo legge `AnimaliBuilder.cs` (prefab Deer).
- `lupo.py --eco=<tipo>` — gli Echi (G17c): `eco`, `vagante`, `divoratore`, `araldo`. Stesso scheletro e stesse
  clip del lupo, corpo deformato per tipo (tabella `ECHI`: scala, zampe allungate, tronco, punte sulla schiena,
  corona di schegge sull'Araldo) e pelle di pietra nera con crepe viola: tre cotture, colore (`_pelo`), rilievo
  (`_pelo_normal`) e dove brilla (`_crepe`, per l'emissione). Niente collare ne' ciuffi.
  `blender -b --python lupo.py -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Animali [cartella foto] --eco=vagante`;
  escono `eco_<tipo>.fbx`. Li legge `EchiBuilder.cs` (prefab Echo, Wanderer, Devourer, Herald); foto e controlli
  in `EchiScreenshot.cs` (`-prefisso`).
- Effetti (G9): non sono script di Blender ma particelle di Unity fatte da codice, senza asset. Il primo è
  `Script/Fx/EcoFumo.cs` (G9a): il fumo viola che si stacca dagli Echi veri e la loro dissolvenza quando il
  server li toglie da vicino. Materiale `Sprites/Default` (sempre nella build) con una nuvoletta 64x64 fatta da
  codice. Fuori dal gioco le particelle si vedono con `ParticleSystem.Simulate` prima della foto
  (`EchiScreenshot`, foto `-fumo`, `-fumo-sera`, `-dissolvenza-1..3`).
  Il secondo è `Script/Fx/ColpoFx.cs` (G9b): i colpi a segno. Dove `EntityView` fa uscire il numero del
  danno, un soffio di polvere e qualche scheggia escono dal bersaglio dal lato della camera, col colore della
  sua materia (carne: polvere di terra; Radicati e abitanti: legno; Custode: pietra; Echi: viola e pietra nera).
  Due soli sistemi per tutto il gioco, a cui ogni colpo aggiunge particelle con `Emit` (tetto 300 ciascuno);
  la polvere usa la nuvoletta di `EcoFumo`, la scheggia è un triangolo 32x32 fatto da codice. I colori si
  scuriscono con la luce dell'ambiente (`ColpoFx.Luce`), perché il materiale non prende luce. Foto e controlli
  in `ColpiScreenshot.cs` (`-prefisso`, `-prima` per le foto senza particelle).
  Il terzo è `Script/Fx/RaccoltaFx.cs` (G9c): raccogliere. Quando il server dice che un nodo ha meno di prima
  (o un orto meno raccolti pronti), `EntityView` chiama `RaccoltaFx.Colpo`: schegge di legno dal tronco a 1,1 m
  (dal ceppo all'ultimo colpo), frammenti di pietra appena fuori dalla roccia (pietre, filoni, vene di cristallo),
  terra che salta in su sopra le piante dell'orto; carcasse, pelli e bestiame niente. Usa i due sistemi di
  `ColpoFx` (`ColpoFx.Soffio`, materia nuova `Terra`), quindi niente sistemi in più. Foto e controlli in
  `RaccoltaScreenshot.cs` (`-prefisso`, `-prima`).
  Il quarto è `Script/Fx/FuocoFx.cs` (G9d1): il fuoco di fornace e falò. `EntityView.ApplyBuilding` lo accende
  una volta sola sul modello vero (il cubo di riserva no): dal camino della fornace (1,3 m) e sopra il falò
  sale fumo grigio che il vento porta un po' di lato (un vento unico per tutto il mondo), ogni tanto una
  scintilla; sul falò anche fiammelle basse; una luce puntiforme arancio senza ombre che trema (due rumori di
  Perlin), sulla fornace davanti alla bocca (+Z del modello), sul falò sopra le braci. Il server non dice se un
  fuoco è acceso: brucia sempre, come la brace del modello. Oltre 60 m dalla camera emissione e luce si fermano.
  Tre sistemi per fuoco (due sulla fornace), materiale e nuvoletta di `EcoFumo`, il fumo scurito con
  `ColpoFx.Luce`. Foto e controlli in `FuocoScreenshot.cs` (`-prefisso`, `-prima`).
  Poi `Script/Fx/BaglioreFx.cs` (G9d3): il bagliore dei cristalli. Sulle vene piene (`VenaCristalloFx`) e
  sull'Affioramento (`AffioramentoFx`) un sistema di scintille per cristallo, fermo appena creato e acceso solo
  in gioco: puntini del colore del grado che salgono piano dalle punte (2,5, 4,5 e 7 al secondo per Comune,
  Raro, Epico, tetto 30 per vena); sull'Affioramento anche un anello di scintille sul bordo della zona di
  cattura. La luce del cristallo respira (fra 0,75 e 1,1, ogni cristallo col suo passo) e oltre 60 m (160
  l'Affioramento) scintille e luce si fermano. Le punte piene e l'Affioramento hanno una luce propria
  (`_EMISSION` con `RealtimeEmissive`), tenuta bassa. Le scintille sono luce: non si scuriscono di sera. La
  scintilla e' una texture 32x32 fatta da codice. Foto e controlli in `BaglioreScreenshot.cs` (`-prefisso`).
  La Fiamma persistente dell'Adepto (G9d2) sta in `Script/Fx/FiammaFx.cs`: `EntityView.ApplyCrystalFlame` la
  mostra a ogni istantanea. La vista resta a scala 1 e la sua primitiva (con il collisore) si spegne; al posto
  del disco arancione un cilindro basso di terra bruciata opaca largo quanto la zona, fiamme basse stirate in
  su (`Stretch`) sparse nel cerchio, un anello di fiamme più fitte sul bordo appena tinto della fazione, un
  velo di fumo, scintille e una luce arancio che trema. Nell'ultimo 0,8 s (secondi dal server) smette di
  nascere e la luce cala; oltre 60 m si ferma. Nuvoletta e puntino di `FuocoFx`, tetto 230 particelle a
  fiamma. Foto e controlli in `FiammaScreenshot.cs` (`-prefisso`, `-prima` per il disco di prima).
  Le abilità (G9e) stanno in `Script/Fx/AbilityFx.cs`: le nove forme di A14r4b/c (arco, cerchio, area,
  linea, scia, lampo, dritta, punto, alleato) sono ora scintille del colore dell'abilità, nate lungo la forma
  e mosse come lei (in fuori sull'anello che si allarga, verso il petto nel lampo, avanti sulla linea,
  ferme e un po' su nella scia, in su su aree e punti); la linea di prima resta sotto, al 45% e più sottile,
  come guida. Un sistema per pezzo, figlio del pezzo e nel suo spazio (segue chi la usa), solo `Emit`, tetto
  `MaxScintille` (100) a pezzo; scintilla tonda 32x32 fatta da codice, non scurita di sera. Fuori dal gioco
  `AbilityFxPezzo.Avanza` le porta avanti con `Simulate`. Foto e controlli in `AbilitaFxScreenshot.cs`
  (`-prefisso`, foto `sera-*`).
- `catalogo_vestiti.py`, `render_veloce.py`, `render_modello.py`, `conta.py` — foto e conteggi per controllare.
- `polyhaven-scarica.sh`, `stoffe-scarica.sh` — cosa è stato scaricato e da dove (rifarli scarica di nuovo).

## Cose imparate (non rifarle sbagliate)

- Gli alberi di Poly Haven sono da film (2-7 milioni di triangoli): inutilizzabili, e decimati diventano scheletri.
- I modelli Poly Haven hanno più varianti e LOD nello stesso FBX: se ne tiene una (`TieniUnaVariante`).
- Il braciere e gli alberi Sapling arrivano coricati: vanno raddrizzati.
- Unity in posa ad A: lo scheletro di riferimento va messo a T (`ProvaStile.Prepara`), sennò le animazioni
  portano le braccia dietro la schiena. La mappa umanoide di MPFB va scritta a mano (`MappaMixamo`).
- Texture con lo stesso nome in cartelle diverse: Unity le confonde. Ogni personaggio ha i suoi file col
  suo nome davanti.
- Le betulle di Sapling sono fatte di migliaia di rametti staccati: il Decimate non le alleggerisce.
  `lod_albero.py` toglie i rametti più corti finché si sta sotto il conto.
- Delle rocce di Poly Haven solo `boulder_01` ha i suoi LOD, e il più leggero ha ancora 8 mila
  triangoli: meglio rifarli da `_LOD0` con `lod_modello.py`. I `rock_moss_set` sono sei-sette rocce
  separate in un file solo, a grandezza vera (1-1,8 m).
- L'acero1 da solo in un prato sembra un cespuglio storto (chioma fino a terra da un lato): nel gioco non c'è.
- Una tunica lunga pesata solo sui fianchi viene bucata dalle cosce appena il personaggio cammina:
  la gonna deve prendere anche i pesi delle gambe (`giocatore.py`).
- Una gonna lunga fino alle caviglie, sopra gambe intere: gli stinchi la bucano appena si cammina. Vanno tolti
  (`giocatore.py`, `STINCHI`); nell'affondo del colpo la gonna dietro fa ancora una punta verso terra.
- I "cespugli" di Poly Haven sono quasi tutti piantine di 20-40 cm (`shrub_01`, `03`, `04`): l'unico
  cespuglio da un metro è `shrub_02`. Le sue foglie sono collegate: il Decimate lo porta da 5-9 mila a
  2500 triangoli senza che si veda (foto `logs/screenshot/g14c-shrub02-decimato.png`).
- Le foto (`_diff_2k.png`) di cespugli e felci hanno l'alfa pieno: il ritaglio sta in `_alpha_2k.png`.
  Unity, vedendo l'alfa tutto pieno, lo butta. `ErbaBuilder.ConAlfa` fa una foto nuova con i due insieme.
  L'erba (`grass_medium`) invece ha l'alfa già nella foto.
- Un pezzo fatto faccia per faccia (il coperchio bombato del baule) va cucito (`remove_doubles`) prima di
  ricalcolare le normali: se no ogni faccia è un'isola, il verso viene a caso e in Unity mezzo coperchio sparisce.
- `bmesh.ops.create_icosphere` con `subdivisions=1` è l'icosaedro nudo (20 facce), non la sfera da 80 di
  Blender: per un sasso tondo serve `subdivisions=2`.
- Le superfici aperte (foglie, la camera dentro la fornace) non vanno ripassate col ricalcolo delle normali:
  le gira a caso. In `strutture.py` stanno in `Pezzi(fissi=...)` e le normali le mette chi le fa.
- Un'armatura copiata dalla tunica e tagliata faccia per faccia ha il bordo delle maniche a scalini: `armature.py`
  liscia i vertici del bordo verso i vicini. Le pieghe fini della camicia della donna (le cuciture sul seno)
  sulla maglia di ferro diventavano due segni: la superficie si spiana e la donna non prende la normal map della
  camicia. `ritingi` fonde la normal map che trova col nome del file: rilanciando senza cancellare quella del giro
  prima, le stoffe si sommano (`armature.py` le cancella).
- Un cappuccio fatto dalla pelle della testa spinta in fuori lungo le normali viene coi buchi in Unity: le
  orecchie hanno facce davanti e dietro, e spinte si rovesciano (Blender disegna anche il retro, Unity no:
  per vederlo come Unity, nei render di controllo `use_backface_culling = True` sui materiali). Spianare
  molto non aiuta: il tubo aperto collassa. `armature.py` fa una sfera intorno alla testa e la restringe
  raggio per raggio sulla pelle (i raggi partono da sotto la nuca, sennò la mascella nasconde il collo).
- Di un lembo aperto (il cappuccio accanto al viso) dal lato opposto si vede il rovescio: senza una fodera
  (`fodera` in `armature.py`) sembra un buco.
- Una mesh fatta in bmesh nasce a faccette: `f.smooth = True`, sennò in Unity si vedono gli spigoli.
- Questo PC ha una MX350 da 2 GB: scene troppo pesanti fanno cadere Unity (D3D11 "device removed").
- Negli animali fatti a tubi un pezzo che parte dentro il corpo deve uscirne davvero: le prime orecchie cadenti
  del cane, messe lungo il fianco della testa, finivano sotto la pelle e il Remesh le cancellava. Si controlla
  la sezione del tronco a quella quota (superellisse, esponente 2,4) e si mette il pezzo fuori di un paio di cm.
- Riscrivendo i prefab dei lupi (`AnimaliBuilder.Batch`) i loro controller escono con gli ID rimescolati e
  materiali e prefab con le fini riga cambiate: se il lupo non è cambiato, quei file non si committano.
- Il metarig "quadrupede di base" di Rigify ha le stesse misure di quello del lupo (zampe lunghe): per un suino
  le posizioni delle ossa vanno scritte a mano. I puntini chiari del brizzolato, forti come sul lupo, su un
  mantello quasi nero sembrano neve: sul cinghiale vanno tenuti scuri e radi.
- Fuori dal gioco (script delle foto) la pelle di un corpo si rifà una sola volta per fotogramma: campionando
  una seconda posa sullo stesso personaggio, le armi (oggetti rigidi) la seguono e il corpo no. Per ogni posa
  servono personaggi nuovi (`ArmiScreenshot.Mossi`).
- Un'immagine a 8 bit riempita a mano (`img.pixels`, le corna del cervo) va scritta coi colori sRGB come si
  pensano: passandoli da `lineare()`, come si fa per i colori dei vertici da cuocere, escono quasi neri.
- Su un animale sul fianco (la morte) il "di lato" del corpo (asse Z) e' il giu' del mondo: la testa si porta a
  terra girando il collo su Z, non su X. Se scende troppo solleva il corpo (la discesa si misura sul punto piu' basso). Le clip di Mixamo si chiamano tutte "mixamo.com": la posa
  si cerca per stato del controller (Idle, Run, Attack), non per nome della clip.
- Un materiale URP Lit acceso da script (`_EMISSION`, `_EmissionMap`) con `globalIlluminationFlags = None`
  viene salvato senza la parola chiave `_EMISSION`: in Unity non brilla niente, anche se in memoria sembrava
  acceso. Va messo `RealtimeEmissive`, come in `StruttureBuilder` e `CustodeBuilder` (`EchiBuilder`, G17c).
- Le crepe degli Echi fatte coi bordi delle celle di Voronoi: senza spezzarle con un rumore che le storce
  (`Mix` del vettore, 0,16) e le spegne a chiazze, la rete fine sembra un nido d'ape o la pelle di una giraffa.
- Un sistema di particelle aggiunto da codice parte da solo: va fermato subito (`Stop` con `StopEmittingAndClear`)
  prima di cambiarne durata e moduli, e fatto partire dopo solo in gioco. Le tre velocità di
  `velocityOverLifetime` vanno date nello stesso modo (tutte due costanti), se no Unity si lamenta. Il renderer
  delle particelle conta fra i `Renderer` del modello: i controlli su tinte e materiali del corpo lo devono
  saltare (G9a). Le nuvolette tagliate dal terreno fanno una riga dritta (niente particelle morbide in URP qui).
- Fuori dal gioco un sistema fermo ignora `Emit`, e dopo un `Simulate` può restare fermo: `ColpoFx` lo
  riaccende (`Play`) prima di ogni colpo. Il materiale `Sprites/Default` non prende luce: di sera una polvere
  chiara brilla da sola, va scurita a mano (G9b). Fuori dal gioco `AudioManager` non si crea (usa
  `DontDestroyOnLoad`): lo script delle foto lo spegne come all'uscita.
- Un soffio che nasce dentro i limiti di una roccia resta nascosto nella roccia, e uno a raso terra nell'orto
  resta fra i cavoli: il punto va messo appena fuori dalla superficie, verso la camera, o sopra le piante (G9c).
  Su un albero i limiti dei renderer comprendono la chioma: il raggio del tronco si prende dal collider.
- In un `MonoBehaviour` una proprietà e un metodo non possono avere lo stesso nome (`Fumo` la proprietà,
  `Fumo(...)` la ricetta): C# non lo compila (CS0102). In `FuocoFx` le ricette si chiamano `RicettaFumo` e
  simili (G9d1). La bocca della fornace di `strutture.py` (-Y in Blender) in Unity guarda +Z del prefab.
- `StruttureBuilder.Batch` riscrive tutti i prefab delle strutture: quelli che non sono cambiati escono con gli ID
  rimescolati e i materiali con le fini riga cambiate. Si committa solo il prefab rifatto (G9d4). Un controllo
  "di lato" misurato dal centro dei limiti sbaglia sulla fornace, che ha la catasta a +X: si misura dalla bocca
  del fumo (`FuocoScreenshot`, G9d4).
- Una luce propria forte (emissione al 45% del colore) su un materiale Lit chiaro lo sbianca: i cristalli
  diventano pastello e perdono il colore del grado. Al 20-22% brillano di sera e restano colorati (G9d3).
  Le scintille piccole (sotto 0,1 m) a dieci metri non si vedono: servono 0,1-0,2 m.
- I gradi dei cristalli partono da 1 (`Grade.Common = 1`, come `CrystalType`): una tabella per grado
  indicizzata da 0 sbaglia di uno (G9d3, preso dai controlli).
- Le classi dell'editor stanno in un altro assembly: quello che serve alle foto va `public`, `internal` non basta.
- Un sistema di particelle figlio di un pezzo che cambia scala (gli anelli che si allargano) con
  `scalingMode = Local` non prende la scala del padre: le particelle si muovono con la loro velocità e non
  si deformano (G9e). Nelle foto fatte dall'alto un `Plane` col materiale di base lucido riflette il sole e
  sembra bianco: materiale URP Lit con `_BaseColor` e `_Smoothness` 0; e la prima foto di una scena
  appena fatta esce slavata anche dopo un `Render` a vuoto: la si fa due volte (`AbilitaFxScreenshot`).
- Una primitiva schiacciata a disco (scala 8 x 0,15 x 8) deforma i suoi figli: il nome, girato verso la camera
  sotto un padre con scale diverse sugli assi, esce stirato in strisce bianche. Per un oggetto piatto la vista
  resta a scala 1 e il disco è un figlio suo (G9d2). E ancora CS0102 (`Fiamme` proprietà e `Fiamme()` ricetta
  dei colori): ci sono ricascato, i metodi dei colori si chiamano `ColoreFiamme` e simili.
- Una fiamma fatta con la nuvoletta tonda sembra una pallina arancione: per le lingue di fuoco il renderer va in
  `Stretch` (`lengthScale` 2,2, `velocityScale` 0,15), senza rotazione (G9d2). Il materiale di base delle
  primitive è lucido: un disco scuro riflette il cielo e sembra ardesia, va reso opaco (`_Smoothness` 0).
