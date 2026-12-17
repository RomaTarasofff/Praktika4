using Microsoft.Data.Sqlite;

namespace Praktika4;

public sealed class PriceDatabase(IConfiguration config, IWebHostEnvironment host)
{
    static PriceDatabase() => SQLitePCL.Batteries_V2.Init();

    public static readonly Store[] Stores =
    [
        new(1, "Rocky Shop", "rocky-shop.ru", "/ekipirovka-dlya-edinoborstv/"),
        new(2, "Идеальный турник", "idealturnik.ru", "/product/")
    ];

    private string DatabasePath => Path.GetFullPath(config["Database:Path"] ?? "App_Data/prices.db", host.ContentRootPath);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            ForeignKeys = true
        }.ToString());
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection db, string sql, params (string Name, object? Value)[] args)
    {
        using var command = Command(db, sql, args);
        command.ExecuteNonQuery();
    }

    public void Initialize()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        using var db = Open();
        Execute(db, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS products (
                id INTEGER PRIMARY KEY, name TEXT NOT NULL, sku TEXT NOT NULL UNIQUE COLLATE NOCASE
            );
            CREATE TABLE IF NOT EXISTS sources (
                id INTEGER PRIMARY KEY, product_id INTEGER NOT NULL REFERENCES products(id),
                store_id INTEGER NOT NULL, url TEXT NOT NULL UNIQUE,
                UNIQUE (product_id, store_id)
            );
            CREATE TABLE IF NOT EXISTS runs (
                id INTEGER PRIMARY KEY, started_utc INTEGER NOT NULL,
                trigger TEXT NOT NULL CHECK(trigger IN ('manual','schedule')),
                finished_utc INTEGER
            );
            CREATE TABLE IF NOT EXISTS observations (
                id INTEGER PRIMARY KEY, run_id INTEGER NOT NULL REFERENCES runs(id),
                source_id INTEGER NOT NULL REFERENCES sources(id), collected_utc INTEGER NOT NULL,
                kopecks INTEGER, error TEXT, UNIQUE(run_id, source_id),
                CHECK ((kopecks > 0 AND error IS NULL) OR (kopecks IS NULL AND error IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS observations_source_idx ON observations(source_id, collected_utc DESC, id DESC);
            CREATE TABLE IF NOT EXISTS schedule (
                id INTEGER PRIMARY KEY CHECK(id=1), enabled INTEGER NOT NULL,
                minutes INTEGER NOT NULL CHECK(minutes BETWEEN 1 AND 10080), next_utc INTEGER NOT NULL
            );
            """);
        var minutes = Math.Clamp(config.GetValue("Collection:DefaultIntervalMinutes", 1440), 1, 10080);
        Execute(db, "INSERT OR IGNORE INTO schedule VALUES(1, 0, $minutes, $next)",
            ("$minutes", minutes), ("$next", DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeSeconds()));
        using var tx = db.BeginTransaction();
        using var seed = Command(db, """
            INSERT OR IGNORE INTO products(id, name, sku) VALUES
            (1, 'Green Hill Junior · белое · 140 см', 'JSJ-10226-1'),
            (2, 'Green Hill Junior · белое · 150 см', 'JSJ-10226-2');
            INSERT OR IGNORE INTO sources(product_id, store_id, url) VALUES
            (1, 1, 'https://rocky-shop.ru/ekipirovka-dlya-edinoborstv/kimono-dlya-dzyudo-junior-9546.html'),
            (2, 1, 'https://rocky-shop.ru/ekipirovka-dlya-edinoborstv/kimono-dlya-dzyudo-junior-9543.html'),
            (1, 2, 'https://idealturnik.ru/product/kimono-dzyudo-green-hill-junior-art-jsc-10226-1-r1-140-kurtka-100-khlopok-350-g-m2-bryuki-65-kh/'),
            (2, 2, 'https://idealturnik.ru/product/kimono-dzyudo-green-hill-junior-art-jsc-10226-2-r2-150-kurtka-100-khlopok-350-g-m2-bryuki-65-kh/');
            """);
        seed.Transaction = tx;
        seed.ExecuteNonQuery();
        tx.Commit();
        Execute(db, "UPDATE runs SET finished_utc=$at WHERE finished_utc IS NULL",
            ("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }

    public void AddProduct(string name, string sku, IReadOnlyList<(int StoreId, string Url)> urls)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var product = Command(db, "INSERT INTO products(name,sku) VALUES($name,$sku) RETURNING id",
            ("$name", name), ("$sku", sku));
        product.Transaction = tx;
        var id = (long)product.ExecuteScalar()!;
        foreach (var (storeId, url) in urls)
        {
            using var source = Command(db, "INSERT INTO sources(product_id,store_id,url) VALUES($id,$store,$url)",
                ("$id", id), ("$store", storeId), ("$url", url));
            source.Transaction = tx;
            source.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void AddSource(int productId, int storeId, string url)
    {
        using var db = Open();
        Execute(db, "INSERT INTO sources(product_id,store_id,url) VALUES($id,$store,$url)",
            ("$id", productId), ("$store", storeId), ("$url", url));
    }

    public List<Source> GetSources()
    {
        using var db = Open();
        using var command = Command(db, "SELECT id, product_id, store_id, url FROM sources ORDER BY store_id, id");
        using var rows = command.ExecuteReader();
        var result = new List<Source>();
        while (rows.Read())
            result.Add(new(rows.GetInt32(0), rows.GetInt32(1), StoreById(rows.GetInt32(2)), rows.GetString(3)));
        return result;
    }

    public List<Product> GetProducts()
    {
        using var db = Open();
        using var products = Command(db, "SELECT id, name, sku FROM products ORDER BY id");
        using var rows = products.ExecuteReader();
        var result = new List<Product>();
        while (rows.Read())
        {
            var id = rows.GetInt32(0);
            var name = rows.GetString(1);
            using var offers = Command(db, """
                SELECT s.store_id, s.url, o.kopecks, o.collected_utc
                FROM sources s LEFT JOIN observations o ON o.id=(
                    SELECT id FROM observations WHERE source_id=s.id AND kopecks IS NOT NULL
                    ORDER BY collected_utc DESC, id DESC LIMIT 1
                ) WHERE s.product_id=$id ORDER BY s.store_id
                """, ("$id", id));
            using var offerRows = offers.ExecuteReader();
            var list = new List<Offer>();
            while (offerRows.Read())
                list.Add(new(StoreById(offerRows.GetInt32(0)).Name, offerRows.GetString(1),
                    offerRows.IsDBNull(2) ? null : offerRows.GetInt64(2),
                    offerRows.IsDBNull(3) ? null : ReadTime(offerRows, 3)));
            using var minimum = Command(db, """
                SELECT s.store_id,o.kopecks,o.collected_utc,r.trigger
                FROM observations o JOIN sources s ON s.id=o.source_id JOIN runs r ON r.id=o.run_id
                WHERE s.product_id=$id AND o.kopecks IS NOT NULL
                ORDER BY o.kopecks, o.collected_utc DESC, o.id DESC LIMIT 1
                """, ("$id", id));
            using var min = minimum.ExecuteReader();
            PriceRow? best = min.Read()
                ? new(name, StoreById(min.GetInt32(0)).Name, min.GetInt64(1), ReadTime(min, 2), min.GetString(3), null)
                : null;
            result.Add(new(id, name, rows.GetString(2), list, best));
        }
        return result;
    }

    public List<PriceRow> GetJournal(int? productId)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT p.name,s.store_id,o.kopecks,o.collected_utc,r.trigger,o.error
            FROM observations o JOIN sources s ON s.id=o.source_id
            JOIN products p ON p.id=s.product_id JOIN runs r ON r.id=o.run_id
            WHERE $id IS NULL OR p.id=$id ORDER BY o.collected_utc DESC, o.id DESC LIMIT 250
            """, ("$id", productId));
        using var rows = command.ExecuteReader();
        var result = new List<PriceRow>();
        while (rows.Read())
            result.Add(new(rows.GetString(0), StoreById(rows.GetInt32(1)).Name,
                rows.IsDBNull(2) ? null : rows.GetInt64(2), ReadTime(rows, 3), rows.GetString(4),
                rows.IsDBNull(5) ? null : rows.GetString(5)));
        return result;
    }

    public Schedule GetSchedule()
    {
        using var db = Open();
        using var command = Command(db, "SELECT enabled,minutes,next_utc FROM schedule WHERE id=1");
        using var row = command.ExecuteReader();
        row.Read();
        return new(row.GetBoolean(0), row.GetInt32(1), ReadTime(row, 2));
    }

    public void SetSchedule(bool enabled, int minutes, DateTimeOffset now)
    {
        using var db = Open();
        Execute(db, "UPDATE schedule SET enabled=$on, minutes=$minutes, next_utc=$next WHERE id=1",
            ("$on", enabled), ("$minutes", minutes), ("$next", now.AddMinutes(minutes).ToUnixTimeSeconds()));
    }

    public long StartRun(string trigger, DateTimeOffset now)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var run = Command(db, "INSERT INTO runs(started_utc,trigger) VALUES($at,$trigger) RETURNING id",
            ("$at", now.ToUnixTimeSeconds()), ("$trigger", trigger));
        run.Transaction = tx;
        var id = (long)run.ExecuteScalar()!;
        if (trigger == "schedule")
        {
            using var move = Command(db, """
                UPDATE schedule SET next_utc=$at + minutes*60 WHERE id=1 AND enabled=1 AND next_utc<=$at
                """, ("$at", now.ToUnixTimeSeconds()));
            move.Transaction = tx;
            if (move.ExecuteNonQuery() == 0)
                return 0;
        }
        tx.Commit();
        return id;
    }

    public void Record(long runId, int sourceId, long? price, string? error, DateTimeOffset at)
    {
        using var db = Open();
        Execute(db, """
            INSERT INTO observations(run_id,source_id,kopecks,error,collected_utc)
            VALUES($run,$source,$price,$error,$at)
            """, ("$run", runId), ("$source", sourceId), ("$price", price), ("$error", error),
            ("$at", at.ToUnixTimeSeconds()));
    }

    public void FinishRun(long runId, DateTimeOffset at)
    {
        using var db = Open();
        Execute(db, "UPDATE runs SET finished_utc=$at WHERE id=$run",
            ("$at", at.ToUnixTimeSeconds()), ("$run", runId));
    }

    private static Store StoreById(int id) => Stores.Single(s => s.Id == id);
    private static DateTimeOffset ReadTime(SqliteDataReader row, int field) =>
        DateTimeOffset.FromUnixTimeSeconds(row.GetInt64(field));
}
