"""Basic end-to-end HTTP smoke test. Run AFTER starting the app.

Usage: python tests/smoke_test.py
Creates/updates the deliberately separate group ТЕСТ-ИСП-99.
"""
import io
import json
import pathlib
import urllib.error
import urllib.parse
import urllib.request
import http.cookiejar
import uuid

BASE = 'http://localhost:5084'
ROOT = pathlib.Path(__file__).resolve().parent.parent
JAR = http.cookiejar.CookieJar()
CLIENT = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(JAR))


def request(path, method='GET', payload=None, boundary=None):
    headers = {'X-Omni-Request': '1'}
    data = payload
    if isinstance(payload, dict):
        data = json.dumps(payload).encode('utf-8')
        headers['Content-Type'] = 'application/json'
    if boundary:
        headers['Content-Type'] = 'multipart/form-data; boundary=' + boundary
    req = urllib.request.Request(BASE + path, data=data, headers=headers, method=method)
    try:
        with CLIENT.open(req, timeout=20) as response:
            return json.load(response)
    except urllib.error.HTTPError as exc:
        print(exc.read().decode('utf-8'))
        raise


def upload(path, filename, group=None, period_id=None):
    boundary = 'omni' + uuid.uuid4().hex
    chunks = []
    if group is not None:
        chunks.extend([
            f'--{boundary}\r\nContent-Disposition: form-data; name="group"\r\n\r\n{group}\r\n'.encode()
        ])
    if period_id is not None:
        chunks.extend([
            f'--{boundary}\r\nContent-Disposition: form-data; name="periodId"\r\n\r\n{period_id}\r\n'.encode()
        ])
    raw = (ROOT / 'samples' / filename).read_bytes()
    chunks.extend([
        f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{filename}"\r\nContent-Type: application/vnd.openxmlformats-officedocument.spreadsheetml.sheet\r\n\r\n'.encode(),
        raw, b'\r\n', f'--{boundary}--\r\n'.encode()
    ])
    return request(path, 'POST', b''.join(chunks), boundary)


if __name__ == '__main__':
    request('/api/login', 'POST', {'username': 'teacher', 'password': '1234'})
    group = 'ТЕСТ-ИСП-99'
    periods = request('/api/periods')
    period = periods[0]['id']

    first = 'оценки_первая_загрузка.xlsx'
    second = 'оценки_повторная_загрузка.xlsx'
    preview = upload('/api/imports/preview', first)
    assert preview['gradeCount'] == 6, preview
    assert not preview['errors'], preview

    a = upload('/api/imports/apply', first, group, period)
    assert a['total'] == 6, a
    b = upload('/api/imports/apply', second, group, period)
    assert b['total'] == 5 and b['removed'] == 1, b
    c = upload('/api/imports/apply', second, group, period)
    assert c['total'] == 5 and c['added'] == 0 and c['removed'] == 0, c

    groups = request('/api/groups')
    group_id = next(x['id'] for x in groups if x['name'] == group)
    grades = request('/api/grades?' + urllib.parse.urlencode({
        'groupId': group_id, 'periodId': period
    }))
    assert len(grades) == 5, grades
    assert all(grade['value'] in {'3', '4', '5'} for grade in grades)
    grade = grades[0]
    corrected = '2' if grade['value'] != '2' else '5'
    request(f"/api/grades/{grade['id']}", 'PUT', {
        'value': corrected,
        'reason': 'Исправление результата при проверке прототипа'
    })
    history = request('/api/changes')
    assert any(item['type'] == 'Оценка'
               and item['reason'] == 'Исправление результата при проверке прототипа'
               and item['oldValue'] == grade['value']
               and item['newValue'] == corrected for item in history), history
    print('OK: authentication, Excel replacement, repeat import, manual-change audit.')
