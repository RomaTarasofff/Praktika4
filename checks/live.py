"""Check a single run against the public catalogue cards."""
import http.cookiejar
import os
import sqlite3
import time
import urllib.parse
import urllib.request
from contextlib import closing
from html.parser import HTMLParser
from pathlib import Path


class FormToken(HTMLParser):
    token = None

    def handle_starttag(self, tag, attrs):
        fields = dict(attrs)
        if tag == 'input' and fields.get('name') == '__RequestVerificationToken':
            self.token = fields['value']


base = os.environ.get('ASPNETCORE_URLS', 'http://127.0.0.1:5184')
client = urllib.request.build_opener(
    urllib.request.ProxyHandler({}),
    urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()),
)

with client.open(base + '/', timeout=10) as response:
    form = FormToken()
    form.feed(response.read().decode())
if form.token is None:
    raise RuntimeError('The catalogue did not provide a form token.')

payload = urllib.parse.urlencode({'__RequestVerificationToken': form.token}).encode()
with client.open(base + '/?handler=Collect', data=payload, timeout=10):
    pass

database = Path(os.environ.get('Database__Path', 'App_Data/prices.db'))
deadline = time.monotonic() + 85
while time.monotonic() < deadline:
    with closing(sqlite3.connect(database)) as connection:
        last = connection.execute("""
            SELECT id FROM runs WHERE trigger='manual' AND finished_utc IS NOT NULL
            ORDER BY id DESC LIMIT 1
        """).fetchone()
        if last:
            observations = connection.execute("""
                SELECT p.sku,s.store_id,o.kopecks,o.error
                FROM observations o JOIN sources s ON s.id=o.source_id
                JOIN products p ON p.id=s.product_id
                WHERE o.run_id=? ORDER BY p.sku, s.store_id
            """, last).fetchall()
            break
    time.sleep(1)
else:
    raise TimeoutError('Live collection did not finish in time.')

stores = {1: 'Rocky Shop', 2: 'Идеальный турник'}
for sku, store, kopecks, error in observations:
    result = error if kopecks is None else f'{kopecks / 100:.2f} RUB'
    print(f'{sku}, {stores[store]}: {result}')
if len(observations) != 4 or any(row[2] is None for row in observations):
    raise RuntimeError('A remote site did not provide a price.')
print('All four live prices were collected and saved.')

