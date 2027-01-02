<p align="center"><img src="src/KnA.App/Assets/kna-256.png" width="128" alt="KnA"></p>

# KnA - Konjiki no Autoencoder 3.3

[English](README.md) · **Italiano**

Encoder e hardsubber quasi automatico by KonjikiNoYami, per **.NET 10**.

Trascina episodi, cartelle, **Blu-ray (BDMV / ISO) o DVD**, scegli un profilo o un preset. KnA trova i sottotitoli giusti, estrae i font,
imprime i sottotitoli con libass e codifica su **CPU o GPU** (NVENC, Quick Sync, AMF, VideoToolbox, VA-API, **Vulkan**):
H.264, HEVC, AV1, VP9, VVC, MPEG-2 e i codec professionali **ProRes, DNxHR, CineForm, FFV1, Ut Video, FFVHuff, JPEG 2000, v210**,
con **HDR10 / HDR10+ / Dolby Vision**, codifica a segmenti riprendibile, **upscaling su GPU o con modelli neurali** e un **assistente LLM** locale.

## Installare con un comando

Copi, incolli, fatto: il comando scarica l'ultima release **pubblicata** e la installa. **Lo stesso comando la aggiorna**;
impostazioni, preset e coda restano.

<details>
<summary><b>App su Windows 10 / 11</b></summary>

In **PowerShell**, non come amministratore:

```powershell
irm https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.ps1 | iex
```

</details>

<details>
<summary><b>App su macOS</b></summary>

Nel **Terminale**:

```bash
curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.sh | bash
```

</details>

<details>
<summary><b>App su Linux</b></summary>

In un terminale, con il tuo utente (senza `sudo`):

```bash
curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.sh | bash
```

</details>

<details>
<summary><b>Server con Docker</b></summary>

Su un host Linux con Docker; una procedura guidata chiede cartelle, password e rete. **Serve KnA 3.3 o successiva**: con una release più vecchia lo dice e non cambia nulla ([dettagli](#docker-server-senza-interfaccia)):

```bash
curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-docker.sh | sudo bash
```

</details>

<details>
<summary><b>Server su Linux senza Docker</b></summary>

Debian, Ubuntu, Fedora, Arch, anche in un container LXC; con procedura guidata ([dettagli](#server-linux-lxc-o-vm-nativo-senza-docker)):

```bash
curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-linux.sh | sudo bash
```

</details>

<details>
<summary><b>Server su Proxmox VE</b></summary>

Sull'host Proxmox: crea anche il container ([dettagli](#proxmox-ve-un-comando-sullhost)):

```bash
bash -c "$(curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/proxmox/kna-lxc.sh)"
```

</details>

<details>
<summary><b>Server su Windows</b></summary>

In un PowerShell **da amministratore**; una procedura guidata installa il servizio. **Serve KnA 3.3 o successiva**: con una release più vecchia lo dice e non cambia nulla ([dettagli](#server-windows-servizio)):

```powershell
irm https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-windows-server.ps1 | iex
```

</details>

L'app finisce in `%LOCALAPPDATA%\Programs\KnA` (Windows), Applicazioni (macOS) o `~/.local/opt/kna` (Linux), con la sua voce nel
menu. Gli script controllano lo SHA-256 del pacchetto, parlano italiano o inglese come il sistema e installano ciò che
manca: su un Linux minimale qualche libreria e un font, su un Mac con una release fino alla 3.2.1 FFmpeg con Homebrew (su un Mac Intel può volerci un'ora o più; dalla 3.3 è dentro l'app).

Per togliere l'app (impostazioni e preset restano), o per vedere prima che cosa farebbe il comando, ci sono `--uninstall` / `--dry-run`
(`-Uninstall` / `-DryRun` su Windows):

```bash
curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.sh | bash -s -- --uninstall
```

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.ps1))) -Uninstall
```

### Novità della 3.3

- **Modalità rapida**: trascini il file, scegli dove va — raggruppato in *Messaggi* (WhatsApp, Telegram, Signal, Discord,
  email), *Social network* (Instagram, Facebook, TikTok, X, Threads, Bluesky, LinkedIn, Snapchat, Pinterest), *Video e
  streaming* (YouTube, Twitch), *Casa e archivio* (TV, archivio) — se serve l'account e una dimensione massima, Avvia.
  KnA sceglie GPU, codec, risoluzione e dimensione; un file troppo lungo per il limite di dimensione o di durata
  dell'app esce a risoluzione più bassa o viene **diviso in parti** che ci stanno. L'editor completo è dietro
  l'interruttore **Pro**.
- **Musica**: album, cartelle e intere discografie convertiti con tag e copertine, fogli CUE e immagini SACD divisi in tracce,
  ReplayGain, tag sistemati con MusicBrainz, librerie Subsonic, file letti dal tuo foobar2000.
- **KnA va bene per il tuo dispositivo?** Un pulsante lo prova e risponde con parole semplici; prepara anche tre profili di qualità per il tuo computer.
- **Controllo qualità** (Pro): VMAF (o SSIM) di qualche secondo codificato rispetto all'immagine prima dell'encoder,
  per confrontare preset, livelli di qualità, dimensioni e filtri con un numero.
- **Account utente** nel server web (amministratori e utenti, ognuno con coda, preset e impostazioni propri, cartelle
  consentite, single sign-on dal proxy).
- **L'app desktop su un server KnA**: lo stesso programma, la GPU del server; caricamenti e risultati da soli, file del
  NAS usati sul posto, **streaming** per i server con poco spazio.
- **File manager** sullo stile di Esplora risorse / Dolphin, web e desktop.
- **Preset dei filtri** con ogni livello spiegato, un fotogramma **prima / dopo** per ogni filtro, l'ordine consigliato.
- **Pacchetti completi**: un solo download per sistema con tutto dentro, anche su Mac (niente Homebrew).
- **Tema Golden Darkness**: nero, oro e cremisi, accanto a chiaro e scuro.

### Novità della 3.2
- **Codifiche riprendibili**: fermi, chiudi KnA o va persino in crash — *Avvia* continua ogni lavoro esattamente da dov'era, senza chiedere.
- **Decodifica hardware** con gli encoder GPU (NVDEC & co.): le sorgenti UHD HEVC non rallentano più NVENC; codifica parallela più veloce.
- **Anteprime veloci**: un fotogramma filtra 5 fotogrammi invece di ~200; le richieste vecchie vengono annullate.
- Impostazioni dell'**encoder avanzato** (valore CRF/CQ, bitrate, preset di velocità, tune, GOP, B-frame, lookahead, opzioni extra),
  **regole di selezione tracce** nei preset e una **gestione preset** che applica solo le parti che scegli.
- **HDR → SDR** con luminosità stabile, scelta della curva di tone mapping e nessun metadato HDR nei file SDR.
- **Davvero portable**: un solo eseguibile, FFmpeg incluso, ogni dipendenza nella sua sottocartella.
- **NVEncC / QSVEncC / VCEEncC** (rigaya) come programma di codifica, GPU-first: decodifica GPU, i filtri di KnA come filtri GPU dell'encoder (ritaglio, deinterlacciamento, HDR → SDR, riduzione rumore, deband, ridimensionamento, nitidezza, sottotitoli impressi, taglio), script letti direttamente (--vpy / --avs), profili velocità / qualità, copia Dolby Vision / HDR10+, parti in parallelo.
- **qaac** (AAC di Apple) per primo, libfdk_aac / fdkaac come ripiego; **modelli Real-ESRGAN e Ollama** scaricabili da Componenti.
- Sfrutta **x86-64-v3/v4** (AVX-512 per x265); le anteprime si generano al rilascio invece che durante lo zapping.

### Novità della 3.1
- **La scheda Tracce elenca tutto** (audio compreso, anche in Demux) e permette di **copiare o convertire ogni traccia** direttamente dalla lista.
- **Allegati e capitoli** si aggiungono, rimuovono e modificano per ogni file.
- **Taglio a più segmenti**: uniti in un unico file, oppure divisi in un elemento in coda per segmento.
- **Runtime AI senza installare Python**: se serve viene scaricato un Python portabile; la build CUDA di PyTorch si adatta al driver.

Tutte le modifiche: [CHANGELOG.md](CHANGELOG.md).

### Novità della 3.0
- **Nuova icona** (una K dorata: l'asta è una pellicola, le diagonali convergono nel "collo di bottiglia" di un autoencoder).
- **Codec professionali e lossless**, scelta del **codec audio** (AAC, HE-AAC, Opus, FLAC, ALAC, PCM, AC-3, E-AC-3, TrueHD, DTS…).
- **Il miglior AAC senza chiedere nulla**: libfdk_aac → AudioToolbox → programma **fdkaac** incluso → AAC di FFmpeg.
- **Build FFmpeg personalizzate**: ogni lavoro usa la build che ha i suoi encoder; l'FFmpeg scaricato è quello del **ramo di release più recente**.
- **Errore chiaro se la GPU scelta non ha l'encoder** (o non ha superato il test), invece di un ripiego silenzioso o di un errore a metà.
- **Blu-ray / DVD / ISO**: un lavoro per ogni titolo (episodio), lingue delle tracce lette dalla playlist.
- **Web**: tutto il file system (o le radici scelte), **file manager con download** (anche cartelle in ZIP), **upload riprendibili**, **cartelle monitorate per preset**.
- **Docker solo con bind mount**, nessun volume.
- **Drag & drop intelligente** su desktop e web.
- **AI**: assistente con Ollama, LM Studio, Unsloth Studio, llama.cpp, vLLM…; upscaling Anime4K / FSRCNNX su GPU e Real-ESRGAN via PyTorch.

| Edizione web (Docker / Proxmox / qualsiasi browser) | Edizione desktop (Windows / macOS / Linux) |
|---|---|
| ![Interfaccia web](docs/screenshots/web-dark.png) | ![Interfaccia desktop](docs/screenshots/desktop-dark.png) |
| ![Editor web: taglio visivo](docs/screenshots/web-editor-trim-it.png) | ![Editor desktop: tracce](docs/screenshots/desktop-editor-tracks-it.png) |
| ![File manager web](docs/screenshots/web-files.png) | ![Cartelle monitorate](docs/screenshots/web-watch-folders.png) |
| ![Upload con abbinamento intelligente](docs/screenshots/web-upload.png) | ![Impostazioni AI](docs/screenshots/web-ai-settings.png) |
| ![Componenti: modelli di upscale e dell'assistente](docs/screenshots/web-components.png) | ![Desktop: codifica in corso](docs/screenshots/desktop-encoding.png) |

## Due interfacce, un solo motore

| | **Edizione web** `src/KnA.Server` | **Edizione desktop** `src/KnA.App` |
|---|---|---|
| Gira su | Docker, LXC/VM Proxmox, NAS o in locale | Windows, macOS (anche Apple Silicon), Linux |
| Interfaccia | Pagina web responsive (anche da telefono), avanzamento in diretta via SSE | Finestra Avalonia nativa, drag & drop, Ctrl+V, Invia a |
| File | Sfogliati sul server (radici multimediali) | Dischi locali |

Entrambe usano **`KnA.Core`**, che si occupa di analisi dei file, costruzione dei comandi, coda, anteprime, preset, aggiornamenti e log.
L'interfaccia è in **italiano** se il sistema (o il browser) è in italiano, altrimenti in **inglese**; si può forzare da *Impostazioni → Generale*.
Temi: come il sistema, chiaro, scuro oppure **Golden Darkness** (nero, oro e cremisi, solo colori) *(dalla 3.3)*.

## Funzioni

### Modalità rapida e interruttore "Pro" *(dalla 3.3)*
Per "comprimi questo per WhatsApp, fatto": il pannello laterale mostra **dove va il file**, raggruppato per categoria —
*Messaggi* (WhatsApp, Telegram, Signal, Discord, email: Gmail / Outlook), *Social network* (Instagram, Facebook,
TikTok, X, Threads, Bluesky, LinkedIn, Snapchat, Pinterest), *Video e streaming* (YouTube, Twitch), *Casa e archivio*
(TV / media player, archivio) — poi, dove l'app ne ha più d'uno, l'account o il modo di invio (Discord gratuito /
Nitro, una Storia o un Reel, l'app del telefono o il web…) e una dimensione massima facoltativa. Avvia.

- KnA sceglie la **GPU** che produce il codec (la CPU se nessuna lo fa), un contenitore e un codec che la destinazione
  riproduce, la risoluzione che vale la pena inviare e la **dimensione finale** come obiettivo (audio, sottotitoli e
  contenitore compresi). Una frase dice cosa farà e da dove viene il limite.
- **Anche la durata deve starci**: quando il file è analizzato, KnA lo confronta con i limiti di dimensione e di durata
  dell'app. Se l'immagine non sarebbe guardabile abbassa la risoluzione (fino a 480p); se non basta **divide il file in
  parti** ("parte 1 di 5"…) che ci stanno ognuna — un video di 3 minuti diventa quattro Storie — e propone un limite più
  grande della stessa app (WhatsApp come documento, un Reel di Instagram). "Se è troppo lungo per il limite, dividilo in
  parti" si può spegnere: allora KnA si limita ad avvisare.
- **I limiti delle app non sono scritti nel programma**: stanno in
  [`quick-destinations.json`](src/KnA.Core/Settings/quick-destinations.json), ognuno con la sua fonte e la data di
  verifica; KnA aggiorna il file da questo repository al massimo una volta a settimana, così un limite cambiato si
  corregge senza una nuova release.
- L'interruttore **Pro** nella barra in alto riporta il modulo di codifica completo, l'editor (✎, doppio clic), il
  comando e il controllo qualità. Una nuova installazione parte in modalità rapida, le impostazioni esistenti restano
  Pro; nel server web ogni account ha il suo interruttore.

### Codec

| Gruppo | Codec | Note |
|---|---|---|
| Distribuzione | H.264, HEVC, AV1, VP9, VVC (H.266), MPEG-2, XviD | 10 bit per HEVC / AV1 / VP9 / VVC |
| Professionali (profilo *Professionale / Lossless*) | ProRes (Proxy…4444 XQ), DNxHR (LB…444), CineForm | MOV / MXF / MKV / AVI, profilo automatico dalla qualità o scelto a mano, croma 4:2:2 / 4:4:4 |
| Lossless | FFV1 (v3, slice CRC), Ut Video, FFVHuff, JPEG 2000, v210 non compresso | profondità di bit della sorgente o scelta (8–16) |
| Audio | AAC, HE-AAC, Opus, MP3, Vorbis, AC-3, E-AC-3, FLAC, ALAC, WavPack, TrueHD, DTS, PCM 16/24/32f | *Automatico* = come il profilo, copia quando possibile; bitrate per coppia di canali |

**Encoder alternativi**: per ogni codec/backend KnA prova più encoder in ordine (AV1 su CPU: SVT-AV1 → libaom → rav1e; JPEG 2000: OpenJPEG → nativo)
e usa il primo che supera una **codifica di prova reale**.

**GPU** (tutte verificate con una codifica di prova):

| Backend | Codec |
|---|---|
| NVIDIA NVENC | H.264, HEVC, AV1 (RTX 40/50) |
| Intel Quick Sync | H.264, HEVC, AV1, VP9, MPEG-2 |
| AMD AMF | H.264, HEVC, AV1 |
| VA-API (Linux) | H.264, HEVC, AV1, VP9, MPEG-2 |
| Apple VideoToolbox | H.264, HEVC, **ProRes** |
| **Vulkan** (qualsiasi GPU, FFmpeg 7.1+ / 8.0+ / 8.1+) | H.264, HEVC, AV1, **FFV1**, ProRes |

Se il backend scelto non ha un encoder per quel codec, o l'encoder non ha superato il test su quel computer, il lavoro viene segnalato
**in errore prima di iniziare**, con l'elenco dei backend disponibili.

**AAC di qualità senza configurare nulla**: libfdk_aac non può essere distribuito dentro un FFmpeg GPL, quindi KnA usa, nell'ordine,
`libfdk_aac` (se una tua build personalizzata ce l'ha) → `aac_at` (AudioToolbox su macOS) → il programma **fdkaac**
(Fraunhofer FDK AAC + frontend Zlib, distribuibile da solo: incluso nei pacchetti di KnA e nell'immagine Docker, installabile dai Componenti;
KnA lo usa come processo separato, ffmpeg → WAV → fdkaac) → l'AAC interno di FFmpeg. Anche l'**HE-AAC** passa da qui.

**FFmpeg personalizzati**: in *Impostazioni → Avanzate* puoi elencare altre build (es. una compilata con libfdk_aac, o una nightly con gli encoder Vulkan)
e i percorsi di ffprobe, fdkaac, dovi_tool, hdr10plus_tool, mkvmerge, vspipe, scxvid. Il rilevamento prova tutte le build; ogni lavoro usa quella che ha
il suo encoder (prima le personalizzate, preferendo quella con libfdk_aac). Il component manager scarica la **build BtbN del ramo di release più recente**
(es. 9.0) o, se lo scegli, master.

### Blu-ray, DVD e immagini ISO
- Cartelle **BDMV** (o la cartella che le contiene), cartelle **VIDEO_TS** e file **.iso** si aggiungono come qualsiasi video.
- Ogni **titolo lungo come un episodio** diventa un lavoro (`Disco - playlist 00002`), oppure solo il titolo principale; le playlist duplicate vengono scartate.
- Lettura: protocollo `bluray:` di FFmpeg (libbluray, anche ISO) e demuxer `dvdvideo` (FFmpeg 7+, anche ISO). Se mancano, KnA legge
  **da solo** le cartelle: parser MPLS/CLPI per i Blu-ray (le clip vengono unite con i punti di inizio/fine giusti) e IFO per i DVD.
- Le **lingue** delle tracce dei Blu-ray vengono lette dalla playlist (il flusso TS non le contiene).

### Upscaling e AI
| Metodo | Dove gira | Per cosa |
|---|---|---|
| Standard (Lanczos) | CPU | riduce soltanto, come prima |
| EWA Lanczos (libplacebo) | qualsiasi GPU Vulkan (su Mac tramite Metal) | ingrandimento di qualità |
| **Anime4K** modi A/B/C/A+A | GPU (libplacebo) | anime, in tempo quasi reale |
| **FSRCNNX** | GPU (libplacebo) | rete neurale piccola, anche live action |
| **Neurale**: Real-ESRGAN, AnimeVideo v3, qualsiasi modello *spandrel* (.pth/.safetensors) o .onnx | PyTorch su CUDA (RTX 50 inclusa), ROCm, Apple MPS, CPU | qualità massima |

Gli shader e il **runtime AI** (ambiente Python privato con la build PyTorch giusta per la tua GPU) si installano da *Componenti*.
**Python non serve**: se nel sistema non ce n'è uno adatto (3.11–3.14; lo stub del Microsoft Store non conta) KnA scarica un **Python portabile**
(python-build-standalone, checksum verificato) nella sua cartella dati. PyTorch arriva da download.pytorch.org con la **build CUDA più recente supportata
dal tuo driver** (letta da `nvidia-smi`; le RTX 50 / Blackwell richiedono CUDA 12.8+), ROCm su AMD/Linux, la build standard su macOS (MPS), CPU negli altri casi.
Il componente mostra la versione di PyTorch installata e la più recente (PyPI) e *Aggiorna* la porta all'ultima; un ambiente creato con un Python troppo
vecchio per l'attuale PyTorch viene ricreato. I modelli ufficiali Real-ESRGAN
si scaricano al primo uso. Il sidecar `ai/kna_upscale.py` decodifica la sorgente con i filtri di KnA, esegue il modello e passa i fotogrammi RGB a 16 bit
all'FFmpeg che codifica: sottotitoli impressi, audio, capitoli, codifica a segmenti e anteprime funzionano come sempre.

**Assistente LLM** (*Impostazioni → AI*): Ollama, LM Studio, **Unsloth Studio**, llama.cpp, vLLM, LocalAI, Jan o un servizio cloud compatibile OpenAI.
- *Chiedi*: "MP4 leggero per Telegram sotto i 2 GB, 720p, sottotitoli impressi" → impostazioni proposte.
- *Analizza i fotogrammi*: un modello **vision** (es. `qwen2.5vl`, `gemma3`, `llava`) guarda alcuni fotogrammi e propone filtri e upscaler.

L'LLM **non codifica il video** (non è quello che sa fare): sceglie le impostazioni. La risposta è un JSON vincolato alle opzioni di KnA,
validato campo per campo e confrontato con il rilevamento hardware; non cambia nulla finché non premi *Usa queste impostazioni*.

### Edizione web: file, upload, download, cartelle monitorate
- **Tutto il file system** del sistema su cui gira (tutti i dischi su Windows, `/` altrove) oppure solo le radici di `KNA_MEDIA_ROOTS`,
  più radici in **sola lettura** (`KNA_READONLY_ROOTS`). Senza password KnA lo segnala nel log.
- **File manager** *(dalla 3.3)* sullo stile di Esplora risorse / Dolphin (web e desktop, quello dell'app desktop su questo computer o
  sul server): posizioni (radici con spazio libero, caricamenti, preferiti, recenti), barra degli indirizzi con indietro /
  avanti / su, vista **dettagli** (colonne ordinabili) o **icone con miniature dei video**, selezione multipla con Ctrl /
  Maiusc e la tastiera (F2, Canc, Ctrl+C / X / V, Ctrl+Maiusc+N, Alt+frecce, F5…), menu contestuale, rinomina, nuova
  cartella, **copia / taglia / incolla e trascinamento** tra cartelle (in background con avanzamento, senza mai
  sovrascrivere: "nome (2)"), **cestino** con ripristino (30 giorni; nell'app desktop su questo computer il cestino del
  sistema), **ricerca** nelle sottocartelle, pannello **proprietà** con i flussi del file, **download** (cartelle in ZIP),
  upload trascinando i file su una cartella, aggiunta alla coda. La stessa finestra sceglie file e cartelle per la coda
  e per l'editor.
- **Upload** dal browser a blocchi da 16 MB, **riprendibili** dopo una disconnessione, direttamente nella cartella di destinazione;
  i video vanno in coda con il preset scelto, sottotitoli/audio/font si agganciano al loro video.
- **Cartelle monitorate**: ogni cartella ha il suo **preset**, cartella di uscita, sottocartelle, avvio automatico della coda e cosa fare dopo
  (lasciare, spostare in `_done`, eliminare). La scansione funziona anche su NAS e bind mount; un file viene preso quando smette di crescere.
  Un riavvio a metà lavoro non perde nulla, e un originale viene spostato o eliminato solo dopo aver controllato i risultati.
- **Radarr, Sonarr, Lidarr**: ciò che importano viene convertito secondo regole decise da te e messo al posto dell'originale,
  e l'app viene avvisata; anche dall'app desktop ([guida](docs/ARR.it.md)).
- Il risultato di ogni lavoro si scarica dal pulsante ⬇ della coda.


### OCR dei sottotitoli

I sottotitoli immagine dei Blu-ray (PGS) e dei DVD (VobSub) diventano testo, come in Subtitle Edit: KnA li decodifica e
li legge con Tesseract 5 e il modello della lingua di ogni traccia. Apri l'**editor OCR** di una traccia per controllare
e correggere ogni riga, attiva "Converti i sottotitoli immagine in testo" per tutti i file, o scegli "Testo (OCR)" per
una traccia. Tesseract e i modelli italiano e inglese sono in ogni pacchetto (le altre lingue si scaricano al primo
uso); PaddleOCR, il secondo motore, si installa con un clic dall'editor OCR.

### Drag & drop intelligente
Desktop e web: video, script, dischi e cartelle vanno in coda; **sottotitoli, audio e font** si agganciano al lavoro su cui li rilasci
o al video con lo stesso nome (`Ep01.ita.ass` → `Ep01.mkv`; in hardsub il sottotitolo diventa quello impresso); i **preset** `.json` vengono importati;
duplicati, file non supportati e cartelle enormi vengono mostrati prima di procedere.

### Codifica
- **Profili**: Universale (H.264/HEVC/AV1/VP9/VVC/MPEG-2), Streaming/Web, **Professionale / Lossless**, Blu-ray AAC / AC-3, Workraw, XviD+MP3,
  Remux→MP4, Remux→MKV, **Immagini** (PNG / JPEG / TIFF / WebP / BMP), **Demux** e keyframe per Aegisub.

- **Codifiche riprendibili**: ogni codifica video viene scritta in pezzi da 60 s da un solo FFmpeg; dopo uno stop, un crash o un
  riavvio *Avvia* la continua dopo l'ultimo pezzo completato, al fotogramma esatto (Impostazioni → Elaborazione).
  Non ancora con NVEncC, QSVEncC, VCEEncC e Apple VideoToolbox: lì una codifica fermata ricomincia dall'inizio.
- **Decodifica hardware** (NVDEC, D3D11VA, VA-API, VideoToolbox) con gli encoder GPU: la CPU non limita più una codifica GPU.
- **Codifica a segmenti** (stile av1an): il video viene diviso sui keyframe, i segmenti vengono codificati in parallelo
  e un lavoro fermato **riparte dall'ultimo segmento completato**. Ideale per gli encoder lenti su CPU (x265, SVT-AV1); con un encoder
  GPU di solito più di due segmenti non aiutano (la GPU ha da uno a tre motori di codifica).
- **HDR**: l'HDR10 viene mantenuto (metadati mastering display e luminanza passati all'encoder) oppure **convertito in SDR**
  in BT.709 (libplacebo se disponibile, altrimenti zscale). La **curva di tone mapping** si sceglie (Spline di default, BT.2390, BT.2446a,
  Hable, Mobius) e la luminosità segue i metadati di mastering, stabile per tutto il film; il rilevamento del picco scena per scena è facoltativo.
  Il file SDR non porta metadati HDR (mastering display, MaxCLL/MaxFALL, HDR10+). **Dolby Vision** (RPU tramite `dovi_tool`) e **HDR10+**
  (tramite `hdr10plus_tool`) vengono conservati da soli in ogni percorso: x265, NVEncC/QSVEncC/VCEEncC, script, tagli (solo i fotogrammi
  tenuti), ritagli (area attiva dell'RPU), encoder GPU di FFmpeg e codifica a segmenti (iniettati nell'HEVC finito); `mkvmerge` scrive il
  record di configurazione Dolby Vision che serve ai TV. Solo un cambio del numero di fotogrammi (frame rate, IVTC) lascia l'HDR statico, e KnA lo dice.
- **Contenitori**: MKV, MP4, MOV, WebM, AVI, TS, con controllo di compatibilità con i codec scelti
  (un AVI non può contenere HEVC, gli allegati richiedono Matroska, e così via).

### Editor per file
Ogni file in coda ha un editor (✎) con queste schede; il pulsante ✂ apre solo il taglio. Dalla 3.3
fa parte del lato **Pro**: la modalità rapida lo nasconde.

1. **Preset**: importa nel file un preset o un profilo: le sue scelte diventano valori visibili nelle altre schede,
   modificabili uno per uno; cosa decide un preset salvato per gli altri file (modalità sottotitoli, audio, regole delle
   tracce).
2. **Taglio**: timeline visuale con miniature e forma d'onda audio, maniglie trascinabili, spostamenti precisi al fotogramma.
   **Più segmenti**: aggiungi quante parti vuoi (*Aggiungi segmento al cursore*), poi **uniscile** in un unico file
   (ogni parte è fatta con le stesse impostazioni e le parti vengono unite senza ricodifica; i capitoli seguono) oppure
   **crea N job in coda**, uno per segmento (file chiamati "… - parte N").
   **Il taglio è sempre applicato per ultimo**, dopo tracce importate, ritardi, filtri e sottotitoli impressi, così un
   sottotitolo importato con un ritardo resta sincronizzato dopo il taglio.
3. **Video**: le tracce video (copia o codifica, ritardo), profilo, codec, encoder e il suo programma (FFmpeg oppure
   NVEncC / QSVEncC / VCEEncC), risoluzione, HDR. *Controllo del bitrate* contiene il valore di qualità esplicito, il
   bitrate o la dimensione finale, il comando dell'encoder, **Stima la dimensione finale** (qualche secondo codificato
   in più punti) e **Controlla la qualità** *(dalla 3.3)* (VMAF, oppure SSIM se la build di FFmpeg non ha libvmaf, rispetto
   all'immagine prima dell'encoder). Ogni **parametro dell'encoder** è nelle sue pagine, letto dall'help dell'encoder,
   senza scrivere nulla.
4. **Audio** e **Sottotitoli**: una scheda per traccia ("+" ne aggiunge una, ✕ la toglie, ← → riordinano, una traccia si
   può duplicare per averla in due formati). Ogni traccia ha lingua, titolo, flag predefinita / forzata, il suo
   **ritardo** e la sua uscita: *copia* oppure AAC / HE-AAC / Opus / AC-3 / E-AC-3 / FLAC / … con bitrate, canali e
   filtri propri (guadagno, loudness EBU R128, frequenza di campionamento); sottotitoli *copia*, SRT / ASS / WebVTT /
   mov_text, impressi, oppure **testo tramite OCR** per i sottotitoli a immagini. **Audio, sottotitoli e font esterni**
   si aggiungono qui (MKV / MKA / MP4: spunti i flussi da importare).
5. **Filtri**: orientamento (i video ruotati dei telefoni vengono riconosciuti), deinterlacciamento (automatico:
   telecinema e interlacciamento vengono analizzati), crop (bande nere trovate da sole), frame rate, il **catalogo dei
   filtri** di VapourSynth / AviSynth+ (denoise, deband, nitidezza, scurimento delle linee, upscaling…) e i filtri propri
   dell'encoder GPU. Ogni filtro ha dei **preset** *(dalla 3.3)* (leggero / medio / forte e tipi di contenuto, con il costo in velocità),
   ogni parametro spiegato, un fotogramma **prima / dopo** e l'**ordine consigliato** (un avviso quando un filtro sta prima
   di uno che dovrebbe seguire). Uno script scritto a mano o filtri FFmpeg personalizzati restano possibili.
6. **Uscita**: contenitore (solo quelli che possono contenere tutti i flussi finali), opzioni immagini o demux,
   **allegati** (togli la spunta per escluderli, aggiungi font, copertine o qualsiasi file), **capitoli** (aggiungi,
   rimuovi, rinomina, "ogni 5 minuti"; sulla timeline originale, i tagli li spostano), destinazione, "salva come preset".
7. **Anteprima**: il fotogramma finale (filtri, sottotitoli impressi, conversione HDR) in qualsiasi punto, più una clip di 6 secondi del risultato.
   Tutte le anteprime (fotogrammi, miniature, forma d'onda, rilevamento crop, clip) funzionano anche con sorgenti VapourSynth e AviSynth.

In **Demux** le tracce, gli allegati e i capitoli spuntati sono i file che vengono estratti.

### Preset
Preset integrati, preset personali salvati da qualsiasi file e una **procedura guidata** che fa solo le domande pertinenti
(a cosa serve, tipo di immagine, codec, encoder — solo GPU che hanno superato il test hardware —, 8/10 bit, livello di
qualità, valore CRF, bitrate o dimensione del file, risoluzione, HDR, pulizia, contenitore, codec/bitrate/canali audio,
lingue, sottotitoli, OCR, segmenti) e mostra cosa farà il preset prima di salvarlo. Nell'editor (matita) un preset o un
profilo si può solo importare: le sue scelte diventano valori visibili nei campi, modificabili uno per uno.

### Robustezza
- **Transport stream** (`.ts`, `.m2ts`…): finestra di analisi più ampia, timestamp rigenerati, pacchetti corrotti e flussi
  dati/teletext sconosciuti ignorati: i metadati strani delle trasmissioni non mandano più in errore FFmpeg.
- Controllo dello spazio libero e dei permessi di scrittura prima di iniziare, watchdog per i processi FFmpeg bloccati, log dei crash,
  rotazione dei log, coda che sopravvive ai riavvii, pulizia dei file temporanei.
- **Non sovrascrive mai nulla**: i nomi seguono un modello (`{name} [{label}]` di default) e si aggiunge un contatore se il nome esiste già.

### Aggiornamenti
- *Impostazioni → Aggiornamenti e componenti* controlla le **release GitHub di questo repository** per una nuova versione di KnA
  (l'app desktop la scarica e la installa; il server mostra come aggiornare il container o il servizio).
- **FFmpeg, ffprobe, dovi_tool e hdr10plus_tool** si installano o aggiornano dalle loro pagine di release ufficiali
  (build FFmpeg di BtbN su Windows/Linux, Homebrew su macOS).
- **Runtime AI**: Python portabile quando serve, PyTorch (CUDA adatto al driver / ROCm / MPS / CPU), spandrel; controllo aggiornamenti su PyPI.

### Integrazione col desktop
- **"Invia a" di Windows**: *Impostazioni → Uscita* aggiunge la voce "KnA" più una voce per ogni preset scelto (aggiunge i file con
  quel preset e avvia la coda). Più file inviati insieme finiscono nella stessa finestra.
- **Linux**: "Apri con", script di Nautilus e menu di servizio di Dolphin con le stesse voci.
- Riga di comando: `KnA [--preset "Nome"] [--start] file-o-cartelle…`

## KnA va bene per il tuo dispositivo?

Premi **KnA va bene per questo computer? Provalo** (coda vuota, riquadro Hardware o Impostazioni → Generale; sul server web lo
stesso pulsante per gli amministratori). KnA crea alcuni brevi video, li converte, riapre i risultati e risponde con parole semplici:
cosa funziona, cosa no, se la scheda grafica aiuta, quanto ci vuole per un film di due ore in Full HD e in 4K (misurati
entrambi; con un processore lento il 4K è una stima, e lo dice). Prova **i video che si hanno davvero**: un DVD, un vecchio Blu-ray
(VC-1), un video ruotato del telefono, una registrazione dello schermo, VP9 e AV1 dal web, ProRes, H.264 a 10 bit, ognuno
confrontato con il suo originale. Fa anche dei
**lavori completi** con un piccolo film suo (due lingue, sottotitoli, un font, capitoli): pronto da inviare e per la TV, copiato in
MKV e MP4, diviso nelle sue tracce, sottotitoli impressi o letti con l'OCR, filtri VapourSynth, una conversione fermata e ripresa,
un film preso da una cartella controllata, un album in un solo file con il suo foglio CUE diviso in tracce FLAC, Opus e AAC;
ogni risultato è confrontato con l'originale. I tuoi file e le
impostazioni non vengono toccati. **Non viene inviato nulla**: il rapporto è un file di testo senza il tuo nome né le tue cartelle.

Da terminale: `KnA --check-hardware --quick` (o `kna-server`); senza `--quick` prova anche ogni filtro GPU e ogni comando,
per il rapporto a chi sviluppa KnA.

## Avvio rapido

### Download (portable)

Scarica l'ultimo pacchetto da **[Releases](https://github.com/KonjikiNoYami1991/KnA/releases/latest)**:

Un pacchetto completo per sistema: scarica quello del tuo computer, non serve altro.

| Sistema | App desktop | Server (interfaccia web) | Avvio |
|---|---|---|---|
| Windows (quasi tutti i PC) | `KnA-Windows-x64.zip` | `KnA-Server-Windows-x64.zip` | estrai dove vuoi (anche su chiavetta), apri `KnA\KnA.exe` |
| Windows su Arm (Snapdragon) | `KnA-Windows-ARM64.zip` | — | come sopra |
| macOS, Apple M1–M4 | `KnA-macOS-AppleSilicon.zip` | Docker | estrai e sposta `KnA.app` in Applicazioni |
| macOS, Intel | `KnA-macOS-Intel.zip` | Docker | come sopra |
| Linux (quasi tutti i PC) | `KnA-Linux-x64.tar.gz` | `KnA-Server-Linux-x64.tar.gz` | `tar xzf KnA-Linux-x64.tar.gz && ./KnA/KnA` |
| Linux su Arm (Raspberry Pi 5…) | `KnA-Linux-ARM64.tar.gz` | `KnA-Server-Linux-ARM64.tar.gz` | come sopra |

Ogni pacchetto è completo: scarichi, estrai, usi. FFmpeg, fdkaac, sacd_extract, Tesseract con i modelli italiano e inglese, il motore
archivi, shader e modelli di upscaling sono dentro (su macOS dentro `KnA.app`, che richiede macOS 15 o successivo; niente
Homebrew). Solo due parti facoltative pesano gigabyte e dipendono dalla GPU: **PyTorch** per l'upscaler AI e
**PaddleOCR**; KnA te li offre con un clic quando scegli una funzione che li usa. Per i server la via più comoda sono
Docker o gli installer Linux / Proxmox qui sotto, che scaricano da soli il pacchetto giusto.

Su Mac il primo avvio di KnA scaricato viene fermato da macOS, perché l'app non è registrata presso Apple: apri Impostazioni di
Sistema → Privacy e sicurezza e scegli **Apri comunque** ([istruzioni di Apple](https://support.apple.com/it-it/102445)). Una volta sola.

I pacchetti portable non richiedono installazioni (.NET e **FFmpeg** sono inclusi) e tengono tutto nella cartella del programma,
ogni cosa nella sua sottocartella:

```
KnA\
  KnA.exe            un solo eseguibile (+ le librerie native dell'interfaccia)
  portable.txt
  tools\ffmpeg\      FFmpeg + FFprobe (build GPL di BtbN) · tools\fdkaac\ · tools\sacd_extract\ · tools\dovi_tool\ · tools\hdr10plus_tool\ · tools\mkvtoolnix\ · tools\shaders\
  tools\nvencc\ tools\qsvencc\ tools\vceencc\   encoder GPU di rigaya (Windows / Linux x64)
  tools\qaac\       qaac (Windows; i file di Apple si estraggono sul tuo PC: Componenti → qaac → Installa)
  tools\vapoursynth\ VapourSynth R83 + Python 3.13 portable + vsjetpack + i plugin del catalogo dei filtri (ogni pacchetto)
  ai\                upscaler AI: script, modelli Real-ESRGAN (Python portabile + PyTorch da Componenti)
  data\              impostazioni, preset, coda, log, file temporanei
```

I pacchetti server hanno la stessa struttura (cartella `KnA-server`, programma `kna-server`).

I componenti installati o aggiornati dall'app finiscono nelle stesse cartelle. Elimina `portable.txt` per usare
la cartella dell'utente. Se la cartella è di sola lettura (es. Programmi) KnA ripiega sulla cartella dell'utente.
L'aggiornamento interno scarica lo stesso pacchetto e sostituisce solo i file del programma (strumenti, modelli e dati restano).

### Proxmox VE: un comando sull'host

Crea un container LXC (risorse, rete, passaggio della GPU, bind mount delle cartelle dei video, mappatura utenti)
e ci installa KnA come servizio nativo, con un wizard:

```bash
bash -c "$(curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/proxmox/kna-lxc.sh)"
```

### Server Linux, LXC o VM (nativo, senza Docker)

Su Debian 12+ / Ubuntu 22.04+ (amd64, arm64), da root. Il wizard chiede cartelle dei video, password, driver GPU e componenti:

```bash
curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-linux.sh | bash
```

Se ufw o firewalld sono attivi l'installer apre la porta web e la UDP 8585 (da cui le app desktop della 3.3 trovano il
server); il riepilogo finale dice come accedere oppure, con una release senza account, se la pagina è protetta.
Si aggiorna con `kna-update`. I due script, la modalità senza domande e i permessi dei bind mount sono spiegati in
**[docs/PROXMOX.it.md](docs/PROXMOX.it.md)**.

### Server Windows (servizio)

In un PowerShell da amministratore. Una **procedura guidata** chiede, passo per passo, le cartelle dei video (scritte, o
scelte in una finestra), la porta, la password e — per le cartelle del NAS — l'account di Windows con cui gira il
servizio; elenca le GPU trovate (e dice quando una non ha il driver), mostra un riepilogo e non cambia nulla prima della
conferma. Poi scarica il pacchetto server, registra il servizio **KnA** (parte con Windows,
si riavvia dopo un crash) e apre nel firewall di Windows la porta web e la UDP 8585 (le app desktop che trovano il
server, 3.3+). Rieseguilo per aggiornare o cambiare le impostazioni; `-Uninstall` rimuove il servizio e le regole del
firewall.

```powershell
irm https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-windows-server.ps1 | iex
```

Con opzioni: salva lo script, poi `.\install-windows-server.ps1 -MediaRoots "D:\Video;\\nas\film" -Password "segreta"`.
Un parametro qualsiasi (o `-Unattended`) salta le domande. `-Password` è la password dell'amministratore dalla 3.3; fino alla 3.2.x protegge la pagina (qualsiasi nome utente), e lo
script avvisa quando installa senza password una release senza account.
Cartelle del NAS: usa percorsi UNC e `-ServiceUser "PC\nome"` (un servizio non vede le lettere di unità mappate).

### Docker (server senza interfaccia)

Un'**immagine pronta** per amd64 e arm64 viene pubblicata a ogni release: `ghcr.io/konjikinoyami1991/kna`.
Solo bind mount (nessun volume Docker): config, video e upload sono cartelle vere sull'host. Dentro: FFmpeg (BtbN),
**fdkaac**, NVEncC/QSVEncC, driver VA-API/QSV/Vulkan e Python per il runtime AI.

Guidata, su qualsiasi host Linux con Docker: chiede la cartella dei video, la password e la rete, trova le GPU (e
installa il Container Toolkit di NVIDIA se serve) e scrive il `compose.yaml` per te:

```bash
curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-docker.sh | sudo bash
```

Oppure a mano:

```bash
curl -fsSLO https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/docker-compose.yml
# modificalo: cartella dei video, PUID/PGID (id -u / id -g), una password
docker compose up -d
```

`PUID`/`PGID` fanno scrivere a KnA i file come il tuo utente; i gruppi dei dispositivi GPU vengono aggiunti da soli.
Aggiornamento: `docker compose pull && docker compose up -d`. Passo passo per **Synology, QNAP, UGREEN, Unraid e Portainer**:
**[docs/DOCKER.it.md](docs/DOCKER.it.md)** ([English](docs/DOCKER.md)).

Per compilare l'immagine da te: togli il commento alla sezione `build:` di docker-compose.yml (argomenti
`FFMPEG=btbn-release` · `btbn-master` · `distro`; `FDKAAC=1`; `RIGAYA=1`) e lancia `docker compose up -d --build`.
Per un LLM sull'host (Ollama, LM Studio…) usa `http://host.docker.internal:<porta>/v1`.

Poi apri `http://<host>:8585`. Le variabili d'ambiente sono elencate in **[docs/PROXMOX.it.md](docs/PROXMOX.it.md#variabili-dambiente)**.

### Desktop dai sorgenti

```bash
dotnet run --project src/KnA.App -c Release
```

Su Windows e Linux, *Impostazioni → Aggiornamenti e componenti* installa FFmpeg (build statica di BtbN del ramo di release più recente, GPL:
libass, x264, x265, SVT-AV1, NVENC, QSV, AMF, VA-API, Vulkan, libplacebo), fdkaac, gli shader Anime4K/FSRCNNX e il runtime AI.
Su macOS esegui `brew install ffmpeg` (l'AAC usa AudioToolbox).

### Edizione web sul tuo PC

```bash
dotnet run --project src/KnA.Server -c Release -- --open
```

### VapourSynth e AviSynth

- **VapourSynth** è incluso in ogni pacchetto (tools/vapoursynth: Python portable, VapourSynth, vsjetpack e i plugin
  del catalogo dei filtri); dal codice sorgente si installa da Impostazioni → Componenti, oppure `KNA_VSPIPE` indica
  un'altra installazione. Legge il video delle codifiche su CPU (Impostazioni → Elaborazione) ed esegue i filtri del
  catalogo; i file `.vpy` si possono aggiungere direttamente alla coda.
- **AviSynth+**: installa AviSynth+ e usa un FFmpeg compilato con `--enable-avisynth`; gli script `.avs` vengono letti da FFmpeg.
  KnA mostra un messaggio chiaro se l'FFmpeg in uso non riesce a leggerli.

Con un frameserver la decodifica avviene nello script, quindi senza decodifica hardware; l'encoder può comunque essere quello della GPU.

## Account (server web) *(dalla 3.3)*

Ognuno accede con il proprio account. Al primo avvio KnA chiede di creare l'**amministratore**, che poi crea,
modifica, disattiva ed elimina gli altri account in **Impostazioni → Account**.

- **Ruoli**: gli *amministratori* gestiscono il server (impostazioni, componenti, cartelle monitorate, account); gli
  *utenti* codificano. Per ogni utente: le **cartelle consentite** (dentro le radici del server; vuoto = tutte) e la
  **modalità avanzata** (script VapourSynth/AviSynth scritti a mano, argomenti extra di encoder e programmi, filtri
  FFmpeg personalizzati: vengono eseguiti sul server, quindi sono spenti per i nuovi utenti; script e argomenti già
  presenti nei preset o nei predefiniti continuano a funzionare).
- **Coda, preset e impostazioni propri**: ogni utente vede e gestisce solo i propri file (il server codifica quelli di
  tutti nell'ordine della coda; *Ferma* ferma solo i suoi), i propri preset accanto a quelli integrati e a quelli
  **condivisi** (degli amministratori), e i propri predefiniti del modulo rapido e tema. Gli amministratori vedono ogni
  job con il nome del proprietario e gestiscono preset, impostazioni e coda di ogni utente in Impostazioni → Account
  (un preset di un utente si può condividere con tutti). Nell'editor, gli utenti senza modalità avanzata vedono
  bloccati i campi di codice e argomenti scritti a mano.
- **Sicurezza**: le password sono salvate come hash PBKDF2-SHA256 con salt (600.000 iterazioni); il browser tiene un
  cookie di sessione HttpOnly, SameSite=Strict (Secure in HTTPS; "resta connesso" = 30 giorni, altrimenti 12 ore di
  inattività); dopo 5 password sbagliate ogni tentativo successivo attende il doppio (per indirizzo e per nome utente,
  fino a 15 minuti). Cambiare la password disconnette l'account dagli altri dispositivi.
- **Script e curl** continuano a usare HTTP Basic: `curl -u nome:password http://server:8585/api/...`.
- **Da `KNA_PASSWORD`** (installazioni precedenti, Docker, servizi Linux e Windows): al primo avvio di questa versione
  la password diventa quella dell'amministratore **`admin`** (`KNA_ADMIN_USER` per un altro nome); HTTP Basic con
  qualsiasi nome utente e quella password funziona finché la password non viene cambiata. Dopo, la variabile non viene
  più usata.
- **Password dimenticata**: `sudo kna-reset-password` (installer Linux, container Proxmox), `docker exec -it kna dotnet
  /app/kna-server.dll --reset-password admin` (Docker) oppure `kna-server --reset-password admin` con la `KNA_DATA_DIR` del
  servizio chiede la nuova password e riattiva l'account, anche mentre KnA è in esecuzione.
- `KNA_AUTH=off` disattiva gli account (sono tutti amministratori): solo in una rete fidata.
- **HTTPS / reverse proxy** (nginx, Caddy, Traefik, Nginx Proxy Manager, su un dominio o sotto un percorso come
  `/kna`): [docs/REVERSE-PROXY.it.md](docs/REVERSE-PROXY.it.md); con il **single sign-on** (Authelia, Authentik,
  oauth2-proxy) KnA prende l'utente che il proxy ha fatto accedere, crea l'account alla prima visita e segue il gruppo
  degli amministratori.

## App desktop su un server KnA *(dalla 3.3)*

L'app desktop può usare un server KnA come motore: un PC potente o un server dell'homelab esegue kna-server, un
portatile esegue l'app desktop. **Impostazioni → Server KnA**: "Cerca nella rete locale" trova i server da sola (oppure
scrivi l'indirizzo), poi l'account del server; la password resta nel portachiavi di sistema (Gestione credenziali di
Windows, Portachiavi di macOS, Secret Service via D-Bus su Linux: GNOME Keyring, KWallet, KeePassXC; nessun programma in più). La barra in alto mostra dove si
codificano i file; tornare a questo computer è un clic.

- Tutto funziona come su questo computer, e gira lì: la coda (avvia, ferma, pausa, ordine, log), l'editor (tracce,
  taglio, filtri, pagine dei parametri, anteprime e forme d'onda, stima della dimensione), l'editor OCR, l'assistente
  AI, i preset del server (condivisi e i tuoi) e il wizard; il pannello hardware mostra quello del server. "File del
  server" mette in coda i file del server dove sono.
- I file del portatile vengono **caricati da soli** (con ripresa; anche sottotitoli, audio e font aggiunti nell'editor
  o trascinati su un job) e i **risultati tornano da soli** nella cartella di
  uscita (o accanto alla sorgente), poi il server cancella ciò che aveva tenuto per loro. Una volta caricato un file il
  portatile si può spegnere: il risultato torna al collegamento successivo. I risultati aspettano nella
  **posta in uscita** dell'account per un numero di giorni e fino a una quota (Impostazioni del server → Posta in
  uscita); una notifica di sistema avvisa quando sono a casa.
- I file in una cartella che anche il server legge (la stessa condivisione del NAS montata su entrambi) vengono **usati
  dove sono**, senza caricarli: KnA li trova da solo (fine del percorso, dimensione e un checksum a campione; niente da
  scrivere) e impara la corrispondenza tra le due cartelle per i successivi; il risultato che il server scrive nella
  condivisione è già a casa.
- **Un server con poco spazio**: KnA gli chiede lo spazio libero e sceglie da sola. Quando il file e il risultato non ci
  stanno, il server **legge il file dal portatile mentre codifica** (streaming) e tiene solo il risultato; la
  connessione viene misurata, viene detto il tempo previsto e il portatile resta sveglio finché il server non l'ha
  letto (deve restare acceso e connesso; chiudere KnA fa aspettare la codifica, che riprende quando KnA torna).
  Impostazioni → Server KnA sceglie Automatico, Caricamento intero o Streaming; anche la pagina web può fare streaming
  dal browser.
- **Un server senza spazio nemmeno per il risultato** *(3.3)*: anche questo lo sceglie da sola. Il server codifica solo il
  video e lo rimanda in pezzi di circa un minuto, ognuno controllato qui prima di essere cancellato là; poi il portatile
  crea il file (audio, sottotitoli, capitoli, Dolby Vision / HDR10+, contenitore) dalla propria sorgente. Se il portatile
  resta indietro il codificatore aspetta, e dopo una connessione persa si riparte dall'ultimo pezzo finito. Serve l'app
  desktop (un browser non può creare il file); non ancora con NVEncC / QSVEncC / VCEEncC o con più tagli uniti, e KnA lo dice.
- Se il server non è raggiungibile, KnA dice perché e intanto codifica su questo computer.
- HTTPS tramite reverse proxy funziona; un certificato autofirmato viene mostrato con la sua impronta e, una volta
  accettato, fissato. L'HTTP semplice fuori dalla rete locale viene segnalato.

La scoperta risponde sulla porta UDP 8585 (`KNA_DISCOVERY_PORT`, `KNA_DISCOVERY=off`; `KNA_PUBLIC_URL` = l'indirizzo da
annunciare). I broadcast non attraversano sottoreti, VPN o reti bridge di Docker: lì scrivi l'indirizzo.

## Variabili d'ambiente

Le variabili segnate *3.3* esistono dalla 3.3; nella 3.2.x `KNA_PASSWORD` è la password HTTP Basic dell'interfaccia web.

| Variabile | Uso |
|---|---|
| `KNA_DATA_DIR` | cartella dati (impostazioni, preset, coda, log, modelli AI) |
| `KNA_PORTABLE` | `1` = modalità portable senza `portable.txt` (dati in `data` accanto al programma) |
| `KNA_MEDIA_ROOTS` | radici in lettura/scrittura, separate da `;` (predefinito: tutto il file system; `/media` in Docker) |
| `KNA_READONLY_ROOTS` | radici in sola lettura |
| `KNA_UPLOAD_DIR` · `KNA_MAX_UPLOAD_GB` | destinazione e limite degli upload |
| `KNA_STREAM_WAIT_MIN` *(3.3)* | modalità streaming: minuti per cui una codifica aspetta un client sparito (predefinito 20) |
| `KNA_PASSWORD` · `KNA_ADMIN_USER` *(3.3)* | solo al primo avvio: crea l'amministratore (nome predefinito `admin`) con questa password |
| `KNA_AUTH` *(3.3)* | `off` = niente account, sono tutti amministratori (solo reti fidate) |
| `KNA_TRUSTED_PROXIES` *(3.3)* | reverse proxy di cui credere alle intestazioni `X-Forwarded-*`: indirizzi, reti (`172.18.0.0/16`) o `private`; questa macchina sempre ([guida](docs/REVERSE-PROXY.it.md)) |
| `KNA_BASE_PATH` *(3.3)* | percorso sotto cui KnA è pubblicato dietro un reverse proxy, es. `/kna` |
| `KNA_DISCOVERY` · `KNA_DISCOVERY_PORT` · `KNA_PUBLIC_URL` *(3.3)* | le app desktop trovano il server nella rete locale (UDP 8585; `off` per spegnerla; l'indirizzo da annunciare) |
| `KNA_SSO` · `KNA_SSO_ADMIN_GROUP` · `KNA_SSO_USER_GROUP` · `KNA_SSO_SECRET` · … *(3.3)* | single sign-on dal proxy: `authelia`, `authentik` o il nome di un'intestazione ([guida](docs/REVERSE-PROXY.it.md#single-sign-on-authelia-authentik-oauth2-proxy)) |
| `KNA_ALLOW_ADVANCED` | consente di modificare dal browser FFmpeg, build personalizzate, argomenti extra, Python |
| `KNA_FFMPEG` · `KNA_FDKAAC` · `KNA_SACD_EXTRACT` · `KNA_VSPIPE` · `KNA_AI_SCRIPT` · `KNA_SEVENZIP` *(3.3)* | percorsi dei programmi |
| `KNA_VULKAN_DEVICE` | GPU Vulkan per libplacebo (indice o parte del nome; `llvmpipe` = CPU) |
| `KNA_URLS` · `KNA_LANG` · `KNA_LOCK_COMPONENTS` · `KNA_ALLOW_POWER_ACTIONS` | come prima |

## Compilazione e test

Servono l'[SDK .NET 10](https://dotnet.microsoft.com/download) e, per i test di integrazione, FFmpeg nel PATH.

```bash
dotnet build KnA.slnx
dotnet test KnA.slnx
```

I test creano media di prova con FFmpeg (video anamorfico, audio 5.1, sottotitoli ASS/SRT, font, una clip HDR10, un transport stream,
un **Blu-ray** con playlist MPLS, un **DVD** con IFO e VOB divisi, una **ISO**) ed eseguono lavori reali: hardsub, softsub, remux, keyframe, tracce esterne,
taglio, demux, immagini, HDR10, codifica a segmenti, tutti i **codec professionali**, i **codec audio**, la pipeline **fdkaac**, cartelle monitorate,
drag & drop, l'assistente LLM (server simulato), più il rendering headless delle finestre desktop.
Facoltativi: `KNA_TEST_VULKAN=1` (+ `KNA_VULKAN_DEVICE=llvmpipe` senza GPU) prova Anime4K, `KNA_TEST_PYTHON=<python con torch>` prova Real-ESRGAN.

Build autonome:

```bash
dotnet publish src/KnA.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
dotnet publish src/KnA.App -c Release -r osx-arm64 --self-contained
dotnet publish src/KnA.Server -c Release -r linux-x64 --self-contained
```

Il push di un tag `v*` avvia `.github/workflows/release.yml`, che compila per tutte le piattaforme e prepara una release **in bozza**
con un pacchetto completo per sistema (la tabella sopra, gli stessi scaricati dall'aggiornamento interno) e `KnA.app`
con l'icona per macOS. fdkaac è in ogni pacchetto; per il component manager è pubblicato anche nella pre-release
`components`, così le release di versione elencano solo i pacchetti di KnA.

## Struttura del progetto

```
src/KnA.Core     motore (senza interfaccia): analisi, piano tracce, filtri, HDR, comandi, codifica a segmenti, coda, anteprime, preset, aggiornamenti,
                 dischi (Media/Discs), cartelle monitorate e drag & drop (Queue), AI (Ai: LLM, upscaler)
ai/              sidecar Python dell'upscaler neurale
branding/        icona (SVG sorgente, script di rendering, .ico/.icns)
build/           build-fdkaac.sh, build-sacd-extract.sh
src/KnA.Server   API ASP.NET Core + interfaccia web (wwwroot), punto d'ingresso Docker
src/KnA.App      app desktop Avalonia
tests/           test xUnit unitari/di integrazione + test headless dell'interfaccia
deploy/          installer nativo Linux/LXC (systemd) e script per i container Proxmox VE
docs/            guida Proxmox, screenshot
```

## Licenza

[GPLv3](LICENSE)
