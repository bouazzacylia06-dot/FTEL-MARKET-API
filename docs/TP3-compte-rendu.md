# TP 3 — Entity Framework Core & Performances — Compte rendu

Projet : FTEL-MARKET-API (ASP.NET Core .NET 10, EF Core 10.0.15, Npgsql, PostgreSQL 17).
Branche : `tp3-ef-performances`.

## Conditions de mesure

- **Jeu de données :** 870 020 lignes générées par `LabDataSeeder` :
  - 20 catégories, 500 vendeurs, 100 000 produits et 500 000 avis ;
  - 10 000 clients, 50 000 commandes et 200 000 lignes de commande.

  La génération a pris 18 min 42 s. La graine Bogus et la date de référence
  sont fixes : le jeu est identique à chaque génération.
- **Mesures :**
  - prises par `LabBench` : temps, nombre de commandes SQL, colonnes du
    premier SELECT et mémoire allouée ;
  - chaque comparaison commence par un échauffement (`WarmupAsync`) ;
  - chaque expérience est rejouée 3 fois et j'indique la médiane ;
  - API compilée en Release.
- **Machine :** un portable peu puissant, avec PostgreSQL dans Docker
  Desktop. Les valeurs absolues sont donc élevées ; ce sont les **écarts entre
  stratégies** qui comptent, et ils sont stables d'une exécution à l'autre.
- **Console SQL coupée pendant les mesures** (`PerformanceLab:LogSqlToConsole=false`) :
  afficher 20 000 INSERT avec leurs paramètres coûte plus cher que de les
  exécuter, ce qui fausserait les mesures. Le SQL reste capturé par
  l'intercepteur et chaque requête du laboratoire est annotée avec `TagWith`.
- **Ordre des mesures :** les parties 5 à 10 ont été mesurées *avant* la
  migration d'index des bonus (`AddCatalogIndexes`), sur le modèle de base.
- **Rejouer une expérience :** chaque partie correspond à une route de
  `LabController` (`/api/lab/...`). Le contrôleur n'existe qu'en environnement
  Development ; ailleurs il répond 404.

## Partie 3 — Modèle de données

- **`Seller` remplace l'entité `User` des TP 1 et 2,** qui jouait déjà le rôle
  de vendeur (`Product.SellerId`). EF Core proposait de supprimer `users` puis de
  créer `sellers` : les vendeurs auraient été perdus et la nouvelle clé étrangère
  aurait échoué sur les produits existants. La migration `AddPerformanceModel` a
  donc été réécrite pour **renommer** la table. Je l'ai vérifiée sur une base
  jetable, dans les deux sens (`Up` et `Down`) : les données sont conservées.
- **`FullName` :** colonne générée par PostgreSQL
  (`HasComputedColumnSql("first_name || ' ' || last_name", stored: true)`).
  Elle est toujours à jour, et on peut filtrer et trier dessus en SQL.
- **Unicité du nom des catégories :** `HasIndex(c => c.Name).IsUnique()`.
- **Relations déclarées explicitement :**
  - `HasMany/WithOne/HasForeignKey` pour les six relations 1-N ;
  - le comportement de suppression est choisi pour chacune : `Restrict` pour
    les catégories, `SetNull` pour le vendeur et le produit d'une ligne de
    commande, `Cascade` pour les avis et les commandes.
- **`UsingEntity` n'est pas utilisé :** il sert à configurer une relation
  plusieurs-à-plusieurs implicite. Le modèle n'en contient pas, car `OrderLine`
  est une table de jointure explicite qui porte des données (quantité, prix).
- **Contraintes CHECK :** note entre 1 et 5, prix strictement positif, stock et
  quantités positifs ou nuls.

## Partie 4 — Outillage

**Q1. Bogus et EFCore.BulkExtensions**

- **Bogus** génère des données fictives réalistes : noms, sociétés, villes,
  e-mails, textes, prix, dates, dans plusieurs langues (ici `fr`). Avec une
  graine fixe (`Randomizer.Seed`), le jeu généré est reproductible.
- **EFCore.BulkExtensions** ajoute des opérations de masse : `BulkInsert`,
  `BulkUpdate`, `BulkDelete` et `BulkInsertOrUpdate`. Elles contournent le
  change tracker et utilisent le mécanisme natif du SGBD : `COPY` binaire sur
  PostgreSQL, `SqlBulkCopy` sur SQL Server.

**Q2. Les quatre classes**

- **`SqlQueryCounter`** (Scoped) compte les commandes SQL exécutées pendant une
  requête HTTP et garde le texte des 12 premières.
- **`QueryCounterInterceptor`** est un `DbCommandInterceptor` qui alimente ce
  compteur. Il voit toutes les commandes exécutées par EF, même celles du lazy
  loading.
- **`LabBench`** mesure une action :
  - temps (`Stopwatch`) ;
  - nombre de requêtes et colonnes du premier SELECT ;
  - mémoire allouée (`GC.GetTotalAllocatedBytes`).

  Il fournit aussi `WarmupAsync`, qui absorbe le coût du premier appel
  (compilation du modèle, ouverture de connexion), et `Isolate`, qui vide le
  change tracker entre deux mesures. Je lui ai ajouté une surcharge générique
  `RunAsync<T>` : l'exemple du sujet renvoie une valeur depuis la lambda, ce
  qui ne compile pas avec un `Func<Task>` (erreur CS8031).
- **`DataSeeder`**, renommé `LabDataSeeder` pour ne pas écraser le seeder du
  TP 1, génère le jeu de données par lots de 20 000 lignes. Je l'ai adapté au
  projet :
  - clés `int` ;
  - noms de tables lus dans le modèle EF, en snake_case ;
  - total des commandes recalculé à partir de leurs lignes ;
  - recalage des séquences d'identité ;
  - `VACUUM (ANALYZE)` en fin de chargement ;
  - délai de 10 minutes, car un `COPY` dépassait les 30 s par défaut sur cette
    machine.

  Il est couvert par 5 tests qui tournent sur une base dédiée.

**Q3. Les instructions de `Program.cs`**

- **Enregistrement des services :**
  - `AddScoped<SqlQueryCounter>()` et `AddScoped<QueryCounterInterceptor>()`
    créent un compteur par requête HTTP, partagé par le DbContext de cette même
    requête.
  - `AddDbContext((serviceProvider, options) => …)` est la surcharge qui donne
    accès au conteneur. Elle permet de récupérer l'intercepteur de la requête en
    cours.
  - `UseNpgsql(...)` choisit le fournisseur PostgreSQL.
  - `AddInterceptors(...)` branche l'intercepteur.
- **En développement uniquement :**
  - `LogTo(Console.WriteLine, [DbLoggerCategory.Database.Command.Name], LogLevel.Information)`
    écrit dans la console chaque commande SQL exécutée et sa durée. Les autres
    catégories sont filtrées.
  - `EnableSensitiveDataLogging()` affiche aussi la valeur des paramètres. C'est
    indispensable pour comprendre une requête, et interdit en production : des
    données personnelles se retrouveraient dans les logs.
- **`AddScoped<DataSeeder>()` et `AddScoped<LabBench>()`** rendent ces classes
  injectables.
- **Après `builder.Build()` :**
  - `app.Services.CreateScope()` : hors requête HTTP, il faut créer un scope
    pour obtenir un service Scoped comme le DbContext.
  - `Database.MigrateAsync()` crée la base si besoin et applique les migrations
    en attente, ce qui déclenche aussi le seeding du TP 1.
  - `SeedAsync()` génère le jeu de données s'il n'existe pas encore.

  Le `using` libère le scope et le DbContext.

Ce que j'ai ajouté à ces instructions :
- `UseSnakeCaseNamingConvention` et `UseLazyLoadingProxies` (partie 7).
- Deux interrupteurs de configuration, désactivés dans les tests :
  `PerformanceLab:SeedOnStartup` et `PerformanceLab:LogSqlToConsole`. Sans eux,
  le seeder vidait la base de tests au démarrage de certains tests.
- Un délai de 10 minutes pour la migration de démarrage, car la construction
  d'un index GIN sur 100 000 lignes dépasse 30 s.

## Partie 5 — Insertions (route `POST /api/lab/insertions`)

**Q4. Chronométrage (médiane de 3 exécutions, table vidée avant chaque stratégie)**

| Stratégie | Lignes | Commandes SQL | Temps | Mémoire |
|---|---|---|---|---|
| (a) `AddAsync` + `SaveChangesAsync` dans la boucle | 1 000 | 1 000 | 28,2 s (≈ 563 s extrapolé à 20 000) | 178 Mo |
| (b) `AddAsync` en boucle + un `SaveChangesAsync` | 20 000 | 20 | 39,6 s | 158 Mo |
| (b') `AddRangeAsync` + un `SaveChangesAsync` | 20 000 | 20 | 35,9 s | 155 Mo |
| (c) `BulkInsertAsync` (+ `SaveChangesAsync`) | 20 000 | 0 (`COPY`) | **0,66 s** | **4,5 Mo** |

- **(a) contre les autres :** un aller-retour réseau et une transaction pour
  chaque ligne. Extrapolé à 20 000 lignes, c'est environ 850 fois plus lent que (c).
- **(b) et (b') :** EF regroupe les INSERT en **20 commandes de 1 000
  instructions** (`INSERT … VALUES (…) RETURNING id;`), dans une seule
  transaction. Elles sont environ 15 fois plus rapides que (a), à volume égal.
  Les deux variantes sont équivalentes : `AddRange` évite seulement 20 000
  appels séparés au change tracker.
- **(c)** est environ 60 fois plus rapide que (b), et alloue 35 fois moins de
  mémoire. Le `SaveChangesAsync` qui suit renvoie **0** : `BulkInsert` ne passe
  pas par le change tracker, il n'y a donc rien à enregistrer. L'intercepteur
  compte 0 commande pour la même raison : le `COPY` est exécuté directement par
  Npgsql, en dehors du pipeline de commandes d'EF.

**Q5. Pourquoi `BulkInsertAsync` est beaucoup plus rapide**

`BulkInsertAsync` utilise le protocole `COPY … FROM STDIN (FORMAT BINARY)` de
PostgreSQL (`NpgsqlBinaryImporter`). Les lignes partent en un seul flux binaire.
Il n'y a pas d'instruction SQL à analyser ligne par ligne, pas de paramètres,
pas de `RETURNING id` à relire. Côté .NET, aucune entité n'est suivie : ni
instantané, ni `DetectChanges`, ni récupération des clés générées. C'est le
chemin de chargement de masse prévu par le SGBD.

Ce qu'on perd : pas de clés générées renvoyées (sauf option), pas
d'intercepteurs `SaveChanges`, pas de graphe d'entités, et les entités ne sont
pas suivies après l'insertion.

## Partie 6 — `IEnumerable` vs `IQueryable`

**Q6. `ToListAsync()` puis `Where` contre `Where` puis `ToListAsync()`**

| | SQL généré | Lignes lues | Temps | Mémoire |
|---|---|---|---|---|
| A — liste puis filtre | `SELECT … FROM products AS p` (sans WHERE) | 100 000 | 12,2 s | 407 Mo |
| B — `IQueryable` | `… WHERE p.price > 1500.0` | 24 730 | 3,1 s | 98 Mo |

Le résultat est identique (24 730 produits). Dans A, `ToListAsync` exécute la
requête tout de suite : les 100 000 produits sont lus, matérialisés et suivis,
puis LINQ to Objects filtre en mémoire. Dans B, le `Where` est ajouté à l'arbre
d'expression et traduit en SQL. PostgreSQL ne renvoie que les lignes utiles :
4 fois plus rapide et 4 fois moins de mémoire.

**Q7. Requête Enumerable contre requête Queryable**

Avec `Where(price > 1500).AsEnumerable().Count(stock > 0)` :
- le `Where` est traduit en SQL ;
- le `Count` ne l'est pas : 24 730 produits complets remontent pour être
  comptés en C# (3,5 s, 100 Mo).

La réécriture `Where(p => p.Price > 1500).CountAsync(p => p.Stock > 0)` produit
`SELECT count(*)::int FROM products AS p WHERE p.price > 1500.0 AND p.stock > 0`.
PostgreSQL ne renvoie **qu'un entier** : 261 ms et 0,01 Mo, soit 13 fois plus
rapide.

- **`IQueryable<T>`** porte un *arbre d'expression* (`Expression<Func<…>>`) que
  le fournisseur EF traduit en SQL. Le travail est fait par la base.
- **`IEnumerable<T>`** porte du *code compilé* (`Func<…>`) exécuté par LINQ to
  Objects, dans le processus .NET, sur des objets déjà chargés.

Tout opérateur appliqué après `AsEnumerable()`, `ToList()` ou une variable
typée `IEnumerable` s'exécute en mémoire.

**Q8. `GetAllWithStock()`, `ToList()`, `AsEnumerable()`**

- **`var test1 = GetAllWithStock();` :** aucune requête (0 commande, 0 ms).
  L'objet renvoyé est un `EntityQueryable<Product>`, une requête décrite mais
  pas exécutée (exécution différée). Seul le type déclaré est `IEnumerable`.
- **`GetAllWithStock().ToList()` :** une requête est exécutée,
  `… WHERE p.stock > 0`, et ramène 99 822 lignes. Le filtre a été composé
  *avant* le passage en `IEnumerable` : il est donc bien en SQL.
- **Piège :** tout ce qui est ajouté *après*, par exemple
  `GetAllWithStock().Where(p => p.Price > 1500).ToList()`, n'est pas traduit. Le
  SQL garde seulement `stock > 0` : 99 822 lignes sont lues, 24 689 sont gardées.

Pour `test3` et `test4`, le SQL est le même, `SELECT … FROM products` sans
WHERE, et le filtre `stock > 0` est fait en C# :
- **`AsEnumerable()` (test3)** lit les lignes au fil de l'eau et les filtre une
  par une ; il n'y a qu'une liste, celle du résultat.
- **`ToList()` (test4)** copie d'abord les 100 000 produits dans une liste
  complète, puis les filtre dans une seconde liste.

Mesuré : 400 Mo contre 397 Mo, et 10 à 15 s chacun. L'avantage attendu de
`AsEnumerable` n'apparaît pas, parce que la requête est suivie : le change
tracker garde de toute façon les 100 000 entités en mémoire. Il ne se verrait
qu'avec `AsNoTracking`.

Dans les deux cas, la vraie correction est d'écrire le filtre *avant*
l'exécution, pour qu'il soit traduit en SQL.

**Q9. Méthode C# `EstEnPromo(p)` dans un `Where`**

Exception `InvalidOperationException` : *« The LINQ expression
'DbSet<Product>().Where(p => LabController.EstEnPromo(p))' could not be
translated… »*.

EF Core ne traduit que des arbres d'expression. Or l'appel d'une méthode C#
n'apparaît dans l'arbre que comme un *appel* : le corps de la méthode est du code
compilé (IL), qu'EF ne peut ni lire ni traduire en SQL. Depuis EF Core 3, EF
refuse d'évaluer silencieusement un filtre côté client, ce qui obligerait à
charger toute la table. Il lève une exception et propose d'ajouter
`AsEnumerable()` explicitement.

**Q10. Propriété calculée `p.EstEnPromo`**

Même exception : *« Translation of member 'EstEnPromo' on entity type 'Product'
failed. This commonly occurs when the specified member is unmapped. »*. Une
propriété sans setter est ignorée par EF (aucune colonne) : EF ne sait pas à
quoi elle correspond en SQL. Elle reste utilisable sur un produit déjà chargé.

**Solution :** écrire la règle comme une expression,
`static readonly Expression<Func<Product, bool>> EstEnPromoExpression = p => p.Stock < 10;`,
puis l'utiliser avec `.Where(EstEnPromoExpression)`. Résultat :
`WHERE p.stock < 10`, 1 972 produits, 573 ms.

## Partie 7 — Chargement des relations (200 premiers produits, triés par Id)

Les proxies sont installés (`UseLazyLoadingProxies()`, navigations `virtual`),
mais `ChangeTracker.LazyLoadingEnabled` vaut `false` par défaut dans le
DbContext : le lazy loading crée des requêtes invisibles (N+1). Seule
l'expérience qui l'étudie le réactive. Un test vérifie que lire une navigation
non chargée ne lance aucune requête.

**Q11. Lazy loading : 382 requêtes**

Le détail de ces 382 requêtes :
- 1 requête pour les 200 produits ;
- 20 pour les catégories ;
- 161 pour les vendeurs ;
- 200 pour les collections d'avis.

Il y a 20 et 161 requêtes, et non 200, parce que les 200 produits n'ont que
20 catégories et 161 vendeurs distincts (vérifié en SQL). Dès qu'une catégorie
est chargée et suivie, EF la rattache aux autres produits qui la référencent :
il ne la recharge pas.

Le problème : chaque lecture d'une navigation non chargée déclenche
silencieusement un aller-retour vers la base. Résultat : 4,3 s pour 200 lignes,
et un coût proportionnel au nombre de lignes affichées. Ce chargement est de
plus **synchrone** : il bloque un thread du serveur pendant l'appel réseau.

**Q12. `Include` : une seule requête**

```sql
SELECT p0.<10 colonnes>, c.id, c.name, s.id, s.company_name, s.country,
       r.id, r.comment, r.created_at, r.product_id, r.rating
FROM (SELECT … FROM products AS p ORDER BY p.id LIMIT @p) AS p0
INNER JOIN categories AS c ON p0.category_id = c.id
LEFT JOIN sellers AS s ON p0.seller_id = s.id
LEFT JOIN reviews AS r ON p0.id = r.product_id
ORDER BY p0.id, c.id, s.id
```

- Une requête de 20 colonnes, en 334 ms.
- Le `Take` est placé dans une sous-requête, pour limiter les *produits* et non
  les lignes jointes.
- `INNER JOIN` pour la catégorie (obligatoire), `LEFT JOIN` pour le vendeur
  (facultatif) et les avis (un produit peut ne pas en avoir).
- Le `ORDER BY` sur les clés permet à EF de regrouper les lignes par entité.
- Inconvénient : la jointure avec une collection **duplique** les colonnes du
  produit, de la catégorie et du vendeur pour chaque avis, soit 1 000 lignes
  pour 200 produits.

**Q13. Explicit loading**

Pour un produit, 4 requêtes :
1. `SELECT … FROM products ORDER BY id LIMIT 1` ;
2. `SELECT c.id, c.name FROM categories WHERE c.id = @p LIMIT 1` ;
3. `SELECT s.id, s.company_name, s.country FROM sellers WHERE s.id = @p LIMIT 1` ;
4. `SELECT r.… FROM reviews WHERE r.product_id = @p`.

Le chargement est à la demande, comme le lazy loading, mais **explicite** et
asynchrone (`LoadAsync`). Appliqué aux 200 produits, il donne le même N+1 :
382 requêtes, 4,6 s.

**Q14. Projection `Select`**

```sql
SELECT p0.id, p0.name, s.company_name, c.name,
  (SELECT count(*)::int FROM reviews AS r WHERE p0.id = r.product_id),
  (SELECT avg(r0.rating::double precision) FROM reviews AS r0 WHERE p0.id = r0.product_id)
FROM (SELECT p.id, p.category_id, p.name, p.seller_id FROM products AS p ORDER BY p.id LIMIT @p) AS p0
LEFT JOIN sellers AS s ON p0.seller_id = s.id
INNER JOIN categories AS c ON p0.category_id = c.id
```

Comparée à `Include` :
- seules les **6 colonnes affichées** sont lues, contre 20 ;
- le nombre d'avis et la moyenne sont **calculés par PostgreSQL** au lieu de
  rapatrier 1 000 avis complets ;
- le résultat fait exactement 200 lignes, sans duplication ;
- les objets sont anonymes, donc non suivis par le change tracker.

Résultat : 132 ms contre 334 ms, et 0,18 Mo contre 5,8 Mo. C'est la stratégie à
privilégier pour un affichage en lecture seule.

**Q15. Tableau de synthèse (200 produits, médiane de 3 exécutions)**

| Stratégie | Nb requêtes SQL | Temps (ms) | Colonnes rapatriées | Mémoire |
|---|---|---|---|---|
| Lazy loading | 382 | 4 346 | 10 (produits), puis 2, 3 et 5 par requête de navigation | 11,1 Mo |
| Eager `Include` | 1 | 334 | 20 (× 1 000 lignes) | 5,8 Mo |
| Explicit loading (200 produits) | 382 (4 pour 1 produit) | 4 559 (171 pour 1 produit) | 10, puis 2, 3 et 5 | 12,7 Mo |
| Projection `Select` | 1 | 132 | 6 (× 200 lignes) | 0,18 Mo |

## Partie 8 — Explosion cartésienne (10 000 commandes, route `GET /api/lab/cartesian`)

**Q16. Single query contre split query**

| | Requêtes | Colonnes | Lignes transférées | Temps (médiane) |
|---|---|---|---|---|
| Single query | 1 | 28 | 201 014 | 71,6 s |
| `AsSplitQuery` | 3 | 7 / 17 / 8 | 10 000 + 40 197 + 200 572 = 250 769 | 57,1 s |

Les lignes transférées sont déduites du graphe chargé.

- **Single query :** une ligne par combinaison (commande, ligne, avis du
  produit). Les 7 colonnes de la commande et les 16 colonnes de la ligne et du
  produit (description comprise) sont répétées pour chacun des 5 avis moyens du
  produit, soit environ 5,6 millions de cellules.
- **Split query :**
  1. les commandes ;
  2. les lignes, avec leur produit joint ;
  3. les avis.

  Chaque donnée n'est transférée qu'une fois, soit environ 2,4 millions de
  cellules, deux fois moins. Le gain de temps est d'environ 20 %.

Le gain reste modéré ici, pour deux raisons :
- les 250 000 entités sont matérialisées et suivies dans les deux cas, ce qui
  domine le temps sur cette machine (≈ 1,05 Go alloué dans les deux cas) ;
- il n'y a qu'une chaîne de collections.

Avec deux collections **sœurs** (par exemple
`Include(p => p.Reviews).Include(p => p.OrderLines)`), le nombre de lignes
devient le **produit** des tailles des collections, et l'explosion est bien plus
forte.

**Q17. Le compromis du split query**

- **Plus d'allers-retours :** 3 requêtes au lieu d'une, coûteuses si la latence
  réseau est élevée.
- **Pas de cohérence garantie :** les requêtes successives ne voient pas
  forcément le même état de la base si une écriture a lieu entre elles. Il faut
  une transaction en isolation `RepeatableRead` ou `Snapshot` si c'est important.
- **Travail répété par la base :** la requête racine (`ORDER BY … LIMIT`) est
  ré-exécutée en sous-requête dans chaque requête enfant. Avec `Skip`/`Take`,
  il faut un tri unique et déterministe, sinon les requêtes ne portent pas sur
  les mêmes lignes.

En résumé : split pour plusieurs collections volumineuses, single query pour des
références ou de petites collections. Le comportement peut être fixé globalement
avec `UseQuerySplittingBehavior`, puis inversé requête par requête.

## Partie 9 — `AsNoTracking`

**Q18. 50 000 produits (médiane de 3 exécutions)**

| | Temps | Mémoire allouée | Entités suivies |
|---|---|---|---|
| Suivi (défaut) | 8,0 s | 251,6 Mo | 50 000 |
| `AsNoTracking()` | 3,6 s | 150,7 Mo | 0 |

Sans suivi, la lecture est **2,2 fois plus rapide** et alloue **40 % de mémoire
en moins**. En mode suivi, EF doit pour chaque entité :
- garder un instantané des valeurs d'origine ;
- l'enregistrer dans la table d'identité ;
- et faire le *fix-up* des navigations.

Pour un `GET` en lecture seule, ce travail est inutile.

**Q19. `AsNoTracking()` puis modification et `SaveChanges()`**

- Mesuré : `SaveChanges` renvoie **0**, sans erreur, et le prix en base reste
  184,29. Le contexte ne connaît pas l'entité, donc la modification est
  **perdue en silence**.
- Pour l'enregistrer, il faut attacher l'entité : `Update()` marque *toutes*
  les colonnes comme modifiées. Mesuré : 1 ligne enregistrée. Mais l'`UPDATE`
  réécrit toutes les colonnes et peut donc écraser une modification concurrente.
  On peut s'en protéger avec un jeton de concurrence.
- Une autre option est de recharger l'entité en mode suivi avant de la modifier.

L'expérience tourne dans une transaction annulée : la base n'est pas modifiée.

**Q20. `AsNoTracking()` puis lazy loading**

Depuis EF Core 8, et donc ici avec EF Core 10, le lazy loading **fonctionne**
aussi sur des entités non suivies. En EF Core 7 et avant, il levait une
`InvalidOperationException` (avertissement `DetachedLazyLoadingWarning`).

Mesuré sur 20 produits, qui ont 13 catégories distinctes :

| | Requêtes | Instances de catégories | Temps |
|---|---|---|---|
| Suivi | 14 (1 + 13) | 13 | 266 ms |
| `AsNoTracking` | **21 (1 + 20)** | **20** | 412 ms |

Sans change tracker, il n'y a **ni résolution d'identité ni fix-up** : chaque
produit recharge sa catégorie, même si un autre produit l'a déjà chargée. Une
même catégorie existe alors en plusieurs exemplaires en mémoire. Le N+1
s'aggrave : une requête par navigation, sans aucun cache.

## Partie 10 — Pagination

**Q21. Pagination en mémoire contre pagination en base**

| | SQL | Lignes lues | Temps | Mémoire |
|---|---|---|---|---|
| `ToListAsync()` puis `Skip`/`Take` | `SELECT … FROM products` | 100 000 | 10,7 s | 407 Mo |
| `OrderBy` + `Skip`/`Take`, puis `ToListAsync()` | `… ORDER BY p.id LIMIT @p OFFSET @p` | 20 | 11 ms | 0,1 Mo |

Écart : environ 1 000 fois.

- **Version 1 :** toute la table est rapatriée et suivie pour n'en afficher que
  20 lignes, et le coût grandit avec la table.
- **Version 2 :** le tri, le `LIMIT` et l'`OFFSET` sont exécutés par
  PostgreSQL, qui ne renvoie que la page.
- **Seule la version 2 a un `ORDER BY` :** sans tri, l'ordre des lignes renvoyées
  par SQL n'est **pas garanti**. Observé : à la page 4 000, la version 1 renvoie
  les Id 80 000 à 80 019, et la version 2 les Id 80 001 à 80 020. Sans tri, une
  page peut donc sauter ou répéter des lignes d'un appel à l'autre.
- **Limite de `OFFSET` :** la base doit quand même parcourir les lignes
  sautées. Pour des pages très profondes, la pagination par clé (*keyset* :
  `WHERE id > @dernierId ORDER BY id LIMIT 20`) a un coût constant.

## Partie 11 — Bonus : `GET /api/catalog/products`

Paramètres :
- **pagination :** `page`, `pageSize` (ramené entre 1 et 100) ;
- **recherche :** `search` sur le nom et la description, avec `ILIKE` ; les
  caractères `%` et `_` sont échappés ;
- **filtres :** `categoryId`, `sellerId`, `minPrice`, `maxPrice`, `inStockOnly`,
  `minRating` ;
- **tri :** `sortBy` (`name`, `price`, `stock`, `createdAt`, `rating`,
  `reviewCount`) et `sortDescending` ;
- **total :** `includeTotal`.

Chaque réponse contient ses **mesures** : temps, requêtes SQL, lignes lues,
entités suivies et mémoire.

Optimisations :
1. **Une seule requête SQL** par page :
   - projection et `AsNoTracking`, donc 0 entité suivie ;
   - filtres, tri, `LIMIT`/`OFFSET` et agrégats (note, nombre d'avis, quantité
     vendue) sont tous calculés par PostgreSQL ;
   - EF place le `LIMIT` dans une sous-requête : les agrégats ne sont calculés
     que pour les 21 lignes de la page.
2. **`pageSize + 1` lignes lues** pour savoir s'il existe une page suivante,
   sans `COUNT(*)`. Le total, qui coûte une seconde requête, n'est calculé que
   si on le demande.
3. **Tri secondaire par Id :** l'ordre est total, donc la pagination est stable.
4. **Index (migration `AddCatalogIndexes`) :**
   - B-tree sur `price`, `name`, `created_at` et `stock` : ils servent aux
     filtres et aux tris « top N » sans trier la table ;
   - **GIN de trigrammes** (`pg_trgm`) sur `name` et `description`, car un
     B-tree ne sert à rien pour `ILIKE '%mot%'` ;
   - **index couvrants** `reviews(product_id) INCLUDE (rating)` et
     `order_lines(product_id) INCLUDE (quantity)` : la note et les ventes se
     calculent par *index-only scan*, sans lire les tables.
5. **Tri par note ou par nombre d'avis :** une seule agrégation des avis
   (`GROUP BY product_id`, jointe aux produits) remplace les 100 000
   sous-requêtes corrélées. Le choix entre les deux formes est fait selon le tri
   demandé. Le filtre `minRating` seul garde la sous-requête corrélée : combinée
   à une catégorie, elle ne porte que sur 5 000 produits. Mesuré : l'agrégation
   globale faisait passer cette combinaison de 395 à 1 900 ms.

Mesures : médiane de 3 appels après échauffement, 1 requête SQL et 0 entité
suivie dans tous les cas, sauf la recherche avec total qui en fait 2.

| Configuration | Avant index | Après optimisation |
|---|---|---|
| Tri par nom (défaut) | 1 330 ms | **31 ms** |
| Tri par prix | 1 156 ms | **42 ms** |
| Tri par date décroissante | 694 ms | **37 ms** |
| Tri par stock | 694 ms | **39 ms** |
| Tri par note décroissante | 20 206 ms | **3 676 ms** |
| Tri par nombre d'avis | 8 055 ms | **3 383 ms** |
| Recherche « wooden » + total | 7 308 ms | **829 ms** |
| Catégorie + prix + stock + note ≥ 4 | 395 ms | **172 ms** |
| Prix > 1 990, tri par prix | 134 ms | **44 ms** |
| Page 4 000 | 1 732 ms | 1 532 ms |

Limites assumées :
- **Tri par note :** il reste coûteux, car il faut agréger 500 000 avis.
  L'étape suivante serait de stocker la note moyenne et le nombre d'avis dans
  `products`, maintenus par un trigger ou au moment de l'écriture d'un avis,
  puis indexés. Le tri deviendrait alors un simple parcours d'index.
- **Pages très profondes :** elles relèvent de la pagination par clé (Q21).

Le catalogue est couvert par 21 tests :
- indicateurs, filtres combinés et les 6 tris ;
- départage des égalités par Id et bornes de `pageSize` ;
- recherche insensible à la casse et échappement de `%` ;
- rejets en 400 et nombre de requêtes SQL par page.

## Partie 12 — Bonus

**Index (`GET /api/lab/indexes`, plans obtenus par `EXPLAIN ANALYZE`)**

| Filtre | Sans index | Avec index |
|---|---|---|
| `price > 1990` (473 lignes) | Seq Scan, 99 527 lignes écartées : **115,7 ms** | Bitmap Index Scan sur `ix_products_price` : **6,1 ms** |
| `category_id = 3 AND price > 1990` (28 lignes) | Bitmap sur `ix_products_category_id` puis filtre sur 5 010 lignes : **26,9 ms** | **BitmapAnd** des deux index : **9,7 ms** |

Les temps sont mesurés dans PostgreSQL. `category_id` était déjà indexé :
EF Core crée un index sur chaque clé étrangère par convention.

**`ExecuteUpdate` contre charger, modifier, `SaveChanges`**

Remise de 10 % sur la catégorie 3, soit 5 010 produits. Chaque variante tourne
dans une transaction annulée.

| | Commandes SQL | Temps (médiane) | Mémoire |
|---|---|---|---|
| Charger, modifier en boucle, `SaveChanges` | 7 (1 SELECT + 6 lots d'UPDATE) | 10,2 s | 61 Mo |
| `ExecuteUpdateAsync` | 1 : `UPDATE products AS p SET price = p.price * 0.9 WHERE p.category_id = @categoryId` | 1,2 s | 0,01 Mo |

`ExecuteUpdate` est environ 9 fois plus rapide, car rien n'est chargé en
mémoire. Mais il contourne le change tracker : les entités déjà chargées ne sont
pas mises à jour, et ni les intercepteurs de `SaveChanges` ni la validation ne
s'exécutent.

**`TagWith`**

Toutes les requêtes du laboratoire et du catalogue sont annotées, par exemple
`-- Lab 6.1 B : filtre traduit en SQL` ou `-- Catalogue`. Le commentaire apparaît
en tête du SQL, dans la console, dans les mesures et dans les logs PostgreSQL.
C'est grâce à lui que j'ai retrouvé la requête du catalogue dans les logs du
serveur pour analyser son plan. Constat : EF n'ajoute pas ce commentaire aux
commandes `ExecuteUpdate`.

## Tests

124 tests réussis, sur une base PostgreSQL dédiée (`ftelmarket_tests`) :
- les 89 tests des TP 1 et 2 ;
- 35 nouveaux tests :
  - 6 sur le modèle (`FullName`, unicité, CHECK, `SetNull`, lazy loading
    désactivé) ;
  - 21 sur le catalogue ;
  - 5 sur le seeder (volumes, totaux, séquences, reproductibilité), sur sa
    propre base ;
  - 3 sur le laboratoire, dont son absence hors environnement Development.
