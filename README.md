# FTELMarket — API

API ASP.NET Core (.NET 10) des TP « Installation et CRUD », « API Externe » et
« Entity Framework Core & Performances ».
Elle sert le front
[FTEL-MARKET-FRONT](https://github.com/chrisfarin2/FTEL-MARKET-FRONT), persiste
les données dans PostgreSQL via Entity Framework Core en *Code First*, et
synchronise clients, produits et commandes depuis l'API tierce **flaky-api**.

## Démarrage

Prérequis : SDK .NET 10, Docker Desktop, outil `dotnet-ef`
(`dotnet tool install --global dotnet-ef`).

```bash
# 1. Base de données PostgreSQL (port 5433 côté hôte)
docker compose up -d

# 2. Création des tables + données initiales (catégories, produits de démo)
cd src/FtelMarket.Api
dotnet ef database update

# 3. API sur http://localhost:5082 (profil "http")
dotnet run
```

- Documentation interactive : <http://localhost:5082/scalar>
- Contrat OpenAPI : <http://localhost:5082/openapi/v1.json>
- Requêtes prêtes à l'emploi : [`FtelMarket.Api.http`](src/FtelMarket.Api/FtelMarket.Api.http)

Puis lancer le front (`docker compose up -d` dans son dépôt) et ouvrir
<http://localhost:3000> : les 5 badges du catalogue passent au vert.

### Synchronisation avec flaky-api (TP « API Externe »)

```bash
# API tierce (documentation : http://localhost:8080/scalar/)
docker run -d --name flaky-api -p 8080:8080 farinchris/flaky-api

# Dans l'ordre : les commandes ont besoin des clients et des produits
curl -X POST http://localhost:5082/api/sync/customers
curl -X POST http://localhost:5082/api/sync/products
curl -X POST http://localhost:5082/api/sync/orders
```

Chaque appel renvoie un bilan (ici, la première synchronisation des clients) :

```json
{ "resource": "customers", "received": 500, "created": 500, "updated": 0,
  "deleted": 0, "skipped": 0, "fetchMilliseconds": 38, "persistMilliseconds": 683 }
```

Logs : `src/FtelMarket.Api/logs/` (texte lisible et JSON structuré, un fichier
par jour, ignorés par git).

### Laboratoire de performance (TP 3)

En développement, l'API génère au démarrage un jeu de données d'environ
860 000 lignes (`PerformanceLab:SeedOnStartup`). **Ce jeu remplace toutes les
données de la base de développement.** La génération ne se fait qu'une fois :
elle est sautée si des avis existent déjà. Comptez une vingtaine de minutes sur
une machine modeste.

```bash
# Mesures sans le SQL dans la console (écrire le SQL fausse les temps)
PerformanceLab__LogSqlToConsole=false dotnet run -c Release

curl http://localhost:5082/api/lab/loading/summary            # une expérience
curl "http://localhost:5082/api/catalog/products?sortBy=price"  # le catalogue
```

Réponses aux 21 questions et mesures : [`docs/TP3-compte-rendu.md`](docs/TP3-compte-rendu.md).

### Tests

```bash
docker compose up -d   # les tests utilisent une base dédiée, ftelmarket_tests
dotnet test
```

124 tests : tests d'intégration (API réelle en mémoire + PostgreSQL) et tests
unitaires de `FlakyService`. flaky-api y est remplacée par un faux serveur
(`FakeFlakyHandler`) : pannes HTTP, coupures réseau, lenteurs, JSON illisible,
pagination, données invalides et synchronisations simultanées sont ainsi testés
de façon déterministe. Le seeder du laboratoire est testé sur sa propre base
(`ftelmarket_lab_tests`), car il vide toutes les tables. Couverture mesurée (coverlet) : 100 % des lignes des
synchronisations, des contrôleurs et du client flaky-api.

```bash
dotnet test --collect:"XPlat Code Coverage"   # rapport coverage.cobertura.xml
```

## Routes

| Méthode  | Route                 | Succès                    | Erreurs                                                     |
| -------- | --------------------- | ------------------------- | ----------------------------------------------------------- |
| `GET`    | `/api/products`       | 200 + tableau de produits | —                                                           |
| `GET`    | `/api/products/{id}`  | 200 + produit             | 404 `{ message }`                                           |
| `GET`    | `/api/categories`     | 200 + tableau             | —                                                           |
| `POST`   | `/api/products`       | 201 + produit + `Location`| 400 ProblemDetails (saisie) · 400 `{ message }` (catégorie) |
| `PUT`    | `/api/products/{id}`  | 200 + produit             | 400 (idem POST) · 404 `{ message }`                         |
| `DELETE` | `/api/products/{id}`  | 204                       | 404 `{ message }`                                           |
| `POST`   | `/api/sync/customers` | 200 + bilan               | 502 `{ message }` (flaky-api en échec, rien n'est modifié) · 409 (synchronisation déjà en cours) |
| `POST`   | `/api/sync/products`  | 200 + bilan               | 502 · 409 (idem)                                            |
| `POST`   | `/api/sync/orders`    | 200 + bilan               | 502 · 409 (idem)                                            |
| `GET`    | `/api/catalog/products` | 200 + page du catalogue et mesures | 400 ProblemDetails (paramètres invalides)          |
| `*`      | `/api/lab/...`        | 200 + mesures (Development uniquement) | 404 hors développement                         |

Deux formats d'erreur, comme l'attend le front (`src/lib/api/errors.ts`) :
les erreurs **de saisie** sont des ProblemDetails (RFC 9457) produits par
`[ApiController]`, avec un dictionnaire `errors` par champ et des messages en
français ; les erreurs **métier** sont un simple `{ "message": "..." }`.

## Organisation

```
src/FtelMarket.Api/
├── Controllers/          Points d'entrée HTTP (ControllerBase + [ApiController])
├── Models/               Contrat d'API : requêtes, réponses, erreurs (DTO)
├── Infrastructure/       Tout ce qui touche à l'extérieur : base de données, API tierce
│   ├── Entities/         Tables : Product, Category, Seller, Review, Customer, Order, OrderLine
│   ├── Configurations/   Fluent API (IEntityTypeConfiguration<T>) par table
│   ├── Migrations/       Générées par `dotnet ef migrations add`
│   ├── Flaky/            Client de flaky-api : FlakySettings, FlakyService, contrats JSON
│   ├── DataSeeder.cs     Données de démonstration (TP 1)
│   └── FtelMarketDbContext.cs
├── Synchronization/      Réconciliation flaky-api -> base (clients, produits, commandes)
├── Performance/          TP 3 : compteur de requêtes, intercepteur, LabDataSeeder
│   └── Lab/              LabBench et LabController (expériences, Development uniquement)
├── appsettings*.json     Configuration (connexion, CORS, flaky-api, niveaux de log)
└── Program.cs            Enregistrement des services et pipeline HTTP
```

`FlakyService` ne fait que parler HTTP ; les `*Synchronizer` ne font que
comparer et écrire en base. Les uns ne connaissent pas les détails des autres :
toutes les erreurs de flaky-api (HTTP, réseau, JSON) arrivent sous une seule
forme, `FlakyApiException`, que le contrôleur traduit en 502.

Une seule synchronisation s'exécute à la fois (`SynchronizationLock`) : une
seconde demande reçoit 409 au lieu de s'exécuter en parallèle. Sans ce verrou,
un test lançant deux synchronisations simultanées obtenait une erreur 500
(violation d'index unique), et une synchronisation des clients pouvait
supprimer en cascade des commandes en cours d'écriture. Le verrou est commun à
toutes les ressources pour cette raison. Il est en mémoire : avec plusieurs
instances de l'API, il faudrait un verrou partagé (`pg_advisory_lock`).

Les **entités** (base) et les **modèles d'API** (contrat) sont volontairement
séparés : la base peut évoluer (ajout de `SellerId`, index…) sans casser le
front, et l'API n'expose jamais un champ par accident.

## Modèle de données

```
sellers (0..1) ──< products >── (1) categories
                      │
                      └──< reviews
```

- **Seller** : `id`, `company_name` (≤ 200, non unique), `country`. Remplace
  la table `users` des TP 1 et 2 (renommée par la migration
  `AddPerformanceModel`, sans perte de données). Supprimer un vendeur laisse ses
  produits sans vendeur (`SET NULL`).
- **Review** : `id`, `rating` (1 à 5, CHECK), `comment`, `created_at`,
  `product_id` (`CASCADE`).
- **Product** : `id`, `name` (≤ 200), `description` (facultative, ≤ 1000),
  `price` `numeric(10,2)` > 0, `stock` ≥ 0, `created_at` (UTC),
  `category_id` (obligatoire), `seller_id` (facultatif).
- **Category** : `id`, `name` (unique, ≤ 100). Une catégorie regroupe plusieurs
  produits ; elle ne peut pas être supprimée tant qu'elle en contient (`RESTRICT`).

Tant qu'il n'y a pas d'authentification, les produits créés sont publiés par le
vendeur `demo` (créé par le seeding).

Les navigations sont `virtual` et les proxies de lazy loading installés, mais le
lazy loading est **désactivé par défaut** (`ChangeTracker.LazyLoadingEnabled = false`) :
il cache des requêtes (problème N+1). Le code charge explicitement ce qu'il lit.

### Données synchronisées depuis flaky-api

```
customers (1) ──< orders (1) ──< order_lines >── (0..1) products
```

- **Customer** : `id`, `external_id` (uuid unique), `first_name`, `last_name`,
  `email`, `city`, `full_name` (colonne générée par PostgreSQL). Un acheteur
  du système e-commerce, distinct d'un `Seller`.
- **Product** (table existante) : + `external_id` (uuid, unique, `NULL` pour un
  produit créé dans la marketplace) et `reference`. Les produits importés
  appartiennent au vendeur `flaky` ; leurs catégories sont retrouvées par nom
  (sans tenir compte de la casse) ou créées.
- **Order** : `id`, `external_id` (unique), `order_number`, `customer_id`,
  `created_at` (UTC), `status` (texte : `EnAttente`, `Validee`, `Expediee`,
  `Livree`, `Annulee`), `total` `numeric(12,2)`. Un client supprimé emporte
  ses commandes (`CASCADE`).
- **OrderLine** : `id`, `order_id` (`CASCADE`), `product_id` (nullable,
  `SET NULL`), `product_reference`, `quantity` > 0, `unit_price` `numeric(10,2)`.
  Référence et prix sont figés au moment de la commande : une facture ne change
  pas si le produit change ou disparaît. Clé technique et non (commande,
  produit) : flaky-api renvoie des commandes avec deux lignes du même produit.

Clés internes (`int`) et identifiants de flaky-api (`external_id`) sont
séparés : la base ne dépend pas des identifiants d'un tiers, et l'index unique
garantit qu'une synchronisation relancée ne crée jamais de doublon.

## Réponses aux questions du TP « Installation et CRUD »

### Rôle des fichiers générés

- **`Program.cs`** : point d'entrée. Il construit l'application en deux temps :
  enregistrement des services dans l'injecteur de dépendances
  (`builder.Services` : contrôleurs, EF Core, CORS, OpenAPI…), puis
  configuration du pipeline de middlewares traversé par chaque requête HTTP
  (gestion d'erreurs, CORS, routage vers les contrôleurs).
- **`appsettings.json`** : configuration de l'application (niveaux de log,
  chaînes de connexion, origines CORS…). `appsettings.{Environnement}.json`
  surcharge ses valeurs selon `ASPNETCORE_ENVIRONMENT` ; ici les identifiants
  de la base de développement sont dans `appsettings.Development.json`.
- **`Properties/launchSettings.json`** : utilisé **uniquement en local** par
  `dotnet run` / Visual Studio. Il définit des profils de lancement (`http` sur
  5082, `https` sur 7236 + 5082), les URL d'écoute et les variables
  d'environnement (`ASPNETCORE_ENVIRONMENT=Development`). Il n'est pas déployé.

### Le prix : `decimal`, `double` ou `float` ?

**`decimal`.** `float` et `double` sont des flottants **binaires** : ils ne
peuvent pas représenter exactement 0,1 ou 19,90 (`0.1 + 0.2 == 0.30000000000000004`).
Sur de l'argent, ces erreurs s'accumulent (totaux, TVA, remises) et faussent
les montants. `decimal` est un type **décimal** à 28-29 chiffres significatifs :
19,90 vaut exactement 19,90. En base, il est stocké en `numeric(10,2)`, lui
aussi exact, au centime près. L'API refuse un prix à plus de 2 décimales
plutôt que de l'arrondir en silence.

### Les dates et les fuseaux horaires

Toutes les dates sont **stockées et échangées en UTC** :
- générées côté serveur avec `TimeProvider.GetUtcNow()` (jamais `DateTime.Now`,
  qui dépend du fuseau du serveur) ;
- stockées en `timestamp with time zone` (PostgreSQL les conserve en UTC) ;
- sérialisées en ISO 8601 avec le suffixe `Z` (`2026-09-02T09:15:00Z`).

Le front convertit dans le fuseau du navigateur au moment de l'affichage. Un
même instant est ainsi correct pour un utilisateur à Paris comme à Montréal,
et les tris/comparaisons restent justes.

## Réponses aux questions du TP « API Externe »

### III. Configuration : `FlakySettings` et `HttpClient`

- `FlakySettings.BaseAddress` porte `[Required(AllowEmptyStrings = false)]` et
  `[Url]`, validés **au démarrage** (`ValidateDataAnnotations` +
  `ValidateOnStart`). Sans section `FlakySettings`, l'application refuse de
  démarrer, au lieu d'échouer au premier appel en production. Démonstration :
  `dotnet run --project src/FtelMarket.Api -- --FlakySettings:BaseAddress=`
  → `OptionsValidationException: ... The BaseAddress field is required.`
- La section est dans `appsettings.Development.json` et **pas** dans
  `appsettings.json` : en production, elle doit être fournie explicitement.
  Une URL n'est pas un secret : pas besoin de user-secrets.
- **Client typé** (`AddHttpClient<FlakyService>`) plutôt que nommé : un seul
  consommateur, pas de clé texte à mal orthographier, dépendance visible dans
  le constructeur. `IHttpClientFactory` réutilise les connexions (pas
  d'épuisement de sockets comme avec un `new HttpClient()` par appel).
- L'adresse se termine par `/` et les chemins n'en commencent pas
  (`"api/customers"`) : c'est la règle de combinaison des `Uri`.

### IV.1 Que constate-t-on en synchronisant les clients ?

Mesures réelles sur flaky-api :

- **~37 % des appels échouent au hasard** (37 sur 100) : 500, 502, 503 ou
  504, avec un corps `{ "error": "...", "code": 503, "flaky": true }`. Sans
  protection, environ 3 synchronisations sur 10 échouaient.
- **Le vrai danger est l'échec en cours de pagination** : avec une liste
  partielle, une synchronisation naïve **supprimerait à tort** tous les
  éléments des pages manquantes. D'où la règle appliquée partout : **lire
  toutes les pages avant d'écrire**, et écrire en **une seule transaction**.
  Si une page échoue, rien n'est modifié et l'API répond 502.
- **La pagination est piégeuse** : `pageSize` au-delà de 500 est ramené
  **silencieusement** à 50. On pagine donc avec la taille *renvoyée*, pas
  demandée.
- **Les données évoluent** : en 20 secondes, 8 commandes ont changé de statut
  (`Validee → Expediee → Livree`). Il faut resynchroniser régulièrement, et
  mettre à jour, pas seulement insérer.
- Création, mise à jour et suppression sont gérées. Un élément invalide est
  ignoré et journalisé, mais **jamais supprimé** pour autant. Une deuxième
  synchronisation sans changement n'écrit rien (0 modifié).

### IV.2 « Pourquoi ça ne marche pas ? » — les logs

Sans logs, impossible de savoir qu'une synchronisation nocturne a échoué, ni
pourquoi. **Serilog** écrit dans `logs/` :

- un fichier **texte** lisible et un fichier **JSON structuré** par jour
  (31 jours conservés) ;
- une ligne par requête HTTP (méthode, chemin, code, durée) ;
- chaque réponse en erreur de flaky-api en `Warning` (code, URL, corps),
  chaque synchronisation abandonnée en `Error` (avec l'exception), chaque bilan
  en `Information`, et les tentatives échouées de Polly.

Les messages sont des **gabarits** (`"... {StatusCode} sur {RequestUri}"`) et
non des chaînes interpolées : dans le JSON, `StatusCode` est un vrai champ, que
l'on peut filtrer (« tous les 504 de la nuit »). Les sorties sont décrites dans
le code ; les **niveaux** viennent de la section `Serilog` de la configuration,
modifiables en production sans redéployer. En production, on ajouterait un
outil qui **alerte** (Sentry, Seq, Datadog…) au lieu d'attendre qu'on lise les
fichiers.

### IV.3 Limiter la dépendance à la stabilité de l'API tierce

Handler standard `Microsoft.Extensions.Http.Resilience` (Polly v8) sur le
client typé :

| Stratégie | Réglage | Rôle |
|---|---|---|
| Retry | 5 tentatives, backoff exponentiel (0,5 s, 1 s, 2 s, 4 s, 8 s) + jitter | absorbe les pannes passagères ; le jitter évite que plusieurs instances retentent en même temps |
| Timeout par tentative | 10 s | un appel bloqué ne fige pas la synchronisation |
| Timeout global | 60 s | borne la durée totale, tentatives comprises |
| Circuit breaker | s'ouvre à 80 % d'échecs (≥ 20 appels / 30 s), pendant 15 s | cesse d'appeler une API réellement tombée ; seuil volontairement au-dessus des ~37 % habituels |
| Méthodes non sûres | aucune nouvelle tentative sur POST/PUT/PATCH/DELETE | rejouer une écriture pourrait l'appliquer deux fois |

Avec 37 % d'échecs, échouer 6 fois de suite a une probabilité de
0,37⁶ ≈ 0,26 %. **Mesuré : 20 synchronisations sur 20 réussies** (contre 7 sur
10 sans résilience), 11 échecs rattrapés sur 31 appels, au pire 4 tentatives.

Au-delà du retry, la meilleure protection est **architecturale** : notre API
sert les données depuis **sa propre base**. Si flaky-api tombe, le catalogue
reste disponible ; seule la fraîcheur des données en souffre. Les réglages
sont surchargeables via la section `FlakySettings:Resilience`.

### V. Synchronisation des produits

Les produits importés rejoignent le **catalogue existant** (ils s'affichent
dans le front), avec un `external_id`. Seuls ces produits sont touchés par la
synchronisation : un produit créé dans la marketplace n'est jamais modifié ni
supprimé. La description, que flaky-api ne fournit pas, est conservée. Les prix
sont lus directement en `decimal` (jamais via `double`) et validés avec les
mêmes règles que la base (> 0, au centime, ≤ 99 999 999,99).

### VI.1 Durée de la synchronisation des commandes (hors appels API)

5 000 commandes et 15 073 lignes. Durée = `persistMilliseconds` du bilan
(après réception des données). Build Release, PostgreSQL 17 dans Docker
Desktop (Windows), 1 synchronisation d'échauffement, puis 3 essais en
**alternant** les deux versions, pour qu'elles subissent les mêmes conditions.

| Version | Table vide (5 000 insertions) | Sans changement |
|---|---|---|
| Directe (`ef07008`) | 4 670 · 4 458 · 4 498 ms → **médiane 4 498 ms** | 399 · 388 · 390 ms → **médiane 390 ms** |
| Optimisée (`ddb3c25`) | 2 067 · 1 388 · 1 371 ms → **médiane 1 388 ms** | 83 · 145 · 143 ms → **médiane 143 ms** |
| **Gain** | **× 3,2** | **× 2,7** |

Ces durées dépendent fortement de la charge de la machine : sur le même poste,
avec le processeur saturé par d'autres applications, la même synchronisation
dépassait 40 s. Ce sont donc les **rapports** entre versions qui comptent, d'où
la mesure alternée.

### VI.2 Comment l'optimiser ?

Ce qui a été fait, d'après les pistes du TP :

| Piste | Version directe | Version optimisée |
|---|---|---|
| Dictionnaires | dictionnaire d'**entités** suivies | `Dictionary<Guid, int>` : identifiant externe → clé interne |
| FK plutôt qu'entités (RAM) | `line.Product = produit` (entité chargée) | `ProductId = 42` (un `int`) ; seules 2 colonnes sont lues |
| Type de chargement EF | `Include(Lines)` suivi : ~20 000 objets dans le change tracker | `AsNoTracking()` + `AsSplitQuery()` : lecture seule, 2 requêtes au lieu d'une jointure qui répète l'en-tête sur chaque ligne |
| Détection des changements | change tracker sur tout le graphe | comparaison **par valeur** de `record`, en mémoire |
| Bulk | 20 000 `INSERT` (même regroupés en lots) | `COPY … FROM STDIN (FORMAT BINARY)` : un flux par table |
| Mises à jour / suppressions | entités chargées puis modifiées | `ExecuteUpdate` / `ExecuteDelete` : SQL direct, sans chargement ; seules les **différences** sont écrites |
| Streaming HTTP (RAM) | — | `ResponseHeadersRead` + désérialisation sur le flux, page par page |

Le COPY fait partie de la **transaction** EF Core : en cas d'erreur, tout est
annulé. Les noms de table et de colonnes du COPY sont lus dans le **modèle EF
Core**, jamais écrits en dur. Les 5 000 commandes restent volontairement en
mémoire avant écriture : c'est le prix du « tout ou rien » (comparer avec une
liste complète), pour quelques Mo seulement.

Pistes suivantes :

- **synchronisation incrémentale** : si flaky-api offrait un filtre
  `updatedSince`, on ne transférerait que les changements ;
- **pages en parallèle** (quelques-unes à la fois, sans saturer l'API) pour
  réduire la durée des appels ;
- **planification** dans un `BackgroundService` (ex. toutes les heures, clients
  puis produits puis commandes) au lieu d'un appel manuel, en réutilisant le
  même `SynchronizationLock` ;
- **pagination côté serveur** de `GET /api/products` : le catalogue renvoie
  désormais ~2 000 produits au front ;
- protéger les routes `/api/sync/*` par une authentification (rôle admin).

## Commandes Entity Framework utiles

```bash
dotnet ef migrations add <Nom> --output-dir Infrastructure/Migrations
dotnet ef database update            # applique les migrations + seeding
dotnet ef migrations list
dotnet ef migrations remove          # dernière migration non appliquée
dotnet ef migrations script          # SQL généré, sans toucher la base
dotnet ef database drop
```

Vérifier les tables en base :

```bash
docker exec -it ftelmarket-api-postgres psql -U ftelmarket -d ftelmarket -c "\d+ products"
```

ou avec DBeaver : hôte `localhost`, port `5433`, base/utilisateur/mot de passe
`ftelmarket`.
