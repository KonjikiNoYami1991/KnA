# Radarr, Sonarr e Lidarr

*[English](ARR.md)*

KnA converte ciò che Radarr, Sonarr e Lidarr importano, secondo regole decise da te, mette il risultato al posto dell'originale e
avvisa l'app. **Impostazioni → Radarr, Sonarr, Lidarr**, nella pagina web (amministratori) e nell'app desktop.

## Configurazione

1. **Aggiungi un'app…**: indirizzo e chiave API (nell'app: Settings → General → Security). *Salva e prova* dice se KnA la
   raggiunge e se vede i suoi file.
2. **Proponi regole** guarda la tua libreria e ne propone alcune prudenti. **Prova sulla libreria** dice che cosa farebbe ogni
   regola, senza toccare niente. Finché non attivi una regola non viene convertito nulla.
3. Su un server KnA, **Webhook… → Aggiungilo a Radarr** fa partire KnA subito a ogni importazione. Senza, KnA controlla ogni 10
   minuti; se KnA o l'app sono spente non si perde niente, perché le importazioni sono lette dalla cronologia dell'app.

Ciò che era già nella libreria viene convertito solo se lo chiedi: **Converti la libreria…**, a partire dai file più grandi, quanti
ne vuoi.

## Regole

Decide la prima regola attiva di cui valgono tutte le condizioni; se non ce n'è nessuna, non succede niente. Una regola converte con
una destinazione o un preset di KnA, oppure lascia il file com'è (utile in cima alla lista: "tag `kna-skip`: lascia com'è").

Il file convertito va **al posto dell'originale** (l'app mantiene qualità, gruppo e lingue, quindi non riscarica il rilascio),
**accanto**, oppure **in un'altra cartella**.

L'originale viene sostituito solo da un risultato completo e controllato:

| Che cosa succede | Che cosa fa KnA |
|---|---|
| il risultato non è più piccolo | lo scarta, l'originale resta |
| la conversione fallisce o si interrompe | l'originale resta |
| finisce con un avviso | l'originale resta finché non scegli *Sostituisci comunque* o *Tieni l'originale* |
| intanto arriva un rilascio migliore | la vecchia conversione è annullata |
| KnA o il computer si fermano durante lo scambio | al prossimo avvio viene annullato e rifatto |
| dopo, l'app non risponde | KnA la avvisa più tardi, per una settimana |

**I download ancora in condivisione (seeding) non vengono toccati**, anche quando sono hard link dei file della libreria: KnA mette
un file nuovo nella libreria e lascia stare l'altro link. Lo spazio si libera quindi solo quando togli anche il download.

## Lidarr: immagine unica con foglio CUE

Lidarr non sa importare un album fatto di un solo file lungo con un foglio CUE. Una regola con *Rilascio: Immagine unica + CUE* (è tra
quelle proposte) lo divide in tracce, di norma copiando l'audio così com'è, e le dà a Lidarr, che le nomina e le mette a posto. KnA deve
vedere anche la cartella dei download (basta la lettura). KnA non tocca il download; è poi Lidarr a rimuoverlo o a lasciarlo, secondo la sua
impostazione *Completed Download Handling*, come dopo ogni importazione.

## Cartelle

KnA deve vedere i file. Di solito non serve scrivere niente: KnA cerca i percorsi dell'app nelle proprie cartelle, confrontando nomi e
dimensioni, e ricorda ciò che trova. Quando non basta, *Cartelle* accetta una coppia per riga: `/movies = /media/film`.

Con Docker, condividi le stesse cartelle con entrambi i container:

```yaml
services:
  radarr:
    image: lscr.io/linuxserver/radarr
    volumes:
      - /srv/media/film:/movies
      - /srv/downloads:/downloads
  kna:
    # …
    environment:
      KNA_MEDIA_ROOTS: /media
    volumes:
      - /srv/media/film:/media/film            # in scrittura: il risultato va lì
      - /srv/downloads:/media/downloads:ro     # solo per le immagini con foglio CUE di Lidarr
```

KnA deve poter scrivere nella libreria con un utente che l'app accetta (stessi `PUID` / `PGID`).

## Il webhook a mano

*Webhook…* mostra un indirizzo da incollare nell'app: Settings → Connect → Webhook, metodo POST, eventi *On File Import* e *On File
Upgrade* (Lidarr: *On Release Import*, *On Upgrade*, *On Import Failure*). L'indirizzo contiene una chiave creata per quell'app: senza,
KnA risponde 401. La chiamata significa solo "guarda adesso": KnA non agisce mai in base al suo contenuto.

Dietro un **reverse proxy con accesso unico (SSO)**, dai all'app l'indirizzo interno di KnA (`http://kna:8585`), oppure lascia passare il
percorso `/api/hooks/arr/` senza l'accesso del proxy: lo protegge la chiave di KnA. Tutto il resto di `/api/` rimane chiuso.

## Sicurezza

Le chiavi API restano dove servono: su un server nelle sue impostazioni (mai inviate al browser), su un computer nel portachiavi del
sistema. Sono inviate solo all'indirizzo che hai scritto, senza seguire reindirizzamenti. I file fuori dalle cartelle multimediali di KnA non
vengono mai toccati.

## Per chi sviluppa

Verificato con Radarr, Sonarr e Lidarr veri da `tests/arr/e2e.py` (workflow *Radarr, Sonarr, Lidarr*), con le loro ultime immagini
Docker. Riferimenti ufficiali delle API: [Radarr](https://radarr.video/docs/api/), [Sonarr](https://sonarr.tv/docs/api/),
[Lidarr](https://lidarr.audio/docs/api/).
