"""Writes tests/XLightsMcp.Audio.Tests/Fixtures/python_json.json: documents and what Python's json.loads makes of
them, as bytes (the way httpx's Response.json() calls it). Each case is the input in hex and either the parsed value
or the error message. NaN and the infinities are written as their names, which is how PythonJson keeps them.

    uv run --no-project python tools/json_oracle.py
"""
import json
import math
import os
import random

SEEDS = [
    '{"a": 1, "b": [true, false, null], "c": "x"}', '[1, 2.5, -3e2, 0.1E-3, -0]', '"\\u00e9\\ud83d\\ude00\\n\\t\\"\\\\\\/"',
    '{"a":{"b":{"c":[[]]}}}', ' \r\n\t{ "k" : "v" , "k" : 2 } ', 'NaN', '[Infinity, -Infinity]', '123456789012345678901234567890',
    '{"x": "\\ud800 lone"}', '{"status": "idle", "volume": 70, "fppd": "running"}', '[]', '{}', '""', '1.0e+10',
    '[1e400, -1e400, 1e-400, 18446744073709551616]',
]
BROKEN = [
    '', ' ', '{', '[', '{"a"', '{"a":', '{"a":1', '{"a":1,', '{"a":1,}', '[1,]', '[1 2]', '{"a" 1}', '{a:1}', "{'a':1}",
    '{"a":1}x', '01', '-', '-a', '1.', '1.e5', '1e', '1e+', '.5', '+1', 'nul', 'tru', 'fals', 'NAN', '"abc', '"a\\',
    '"\\x"', '"\\u12"', '"\\u12G4"', '"\x01"', '"a\nb"', '[1,\n2,\n,3]', '{"a":1}\n\n{', '<html>', '\ufeff{}', '{"a":1 , }',
    '[,]', '{,}', '{"a":1,"b"}', '["a" "b"]', '[1,  ]', '{"a":[}', 'true false', '"\\ud800\\u12"', '"\\ud800\\udc0"',
]
BYTES = [
    b'\xef\xbb\xbf{"a": 1}', b'\xff', b'\x80abc', b'{"a": "\xc3"}', b'{"a": "\xc3\x28"}', b'"\xe2\x82"', b'"\xe2\x28\xa1"',
    b'"\xe2\x82\x28"', b'"\xed\xa0\x80"', b'"\xed\xa0"', b'"\xe0\x80\x80"', b'"\xf0\x9f\x98\x80"', b'"\xf0\x9f\x98"',
    b'"\xf0\x9f\x28\x80"', b'"\xf0\x80\x80\x80"', b'"\xf4\x90\x80\x80"', b'"\xf5\x80\x80\x80"', b'\xc0\xaf', b'"\xe2\x82\xac"',
    '{"a": "\u00e9"}'.encode('utf-16-le'), '{"a": 1}'.encode('utf-16-be'), '{"a": 1}'.encode('utf-16'),
    '{"a": 1}'.encode('utf-32'), '[1]'.encode('utf-32-le'), '"x"'.encode('utf-16-le'),
    b'\xef\xbb\xbf\xef\xbb\xbf{}', b'{"\xe2\x82\xac": 1}\xff',
]


def mutate(rng, s):
    chars = list(s)
    for _ in range(rng.randint(1, 3)):
        op = rng.random()
        pos = rng.randint(0, len(chars))
        if op < 0.4 and chars:
            del chars[min(pos, len(chars) - 1)]
        elif op < 0.8:
            chars.insert(pos, rng.choice('{}[],:" \n\\u0e-.+abtrnfNI1\x00\x1f'))
        elif chars:
            chars = chars[:pos]
    return ''.join(chars)


def expected(data):
    try:
        value = json.loads(data)
    except (json.JSONDecodeError, UnicodeDecodeError) as e:
        return {"error": str(e)}

    def plain(v):
        if isinstance(v, float) and (math.isnan(v) or math.isinf(v)):
            return 'NaN' if math.isnan(v) else ('Infinity' if v > 0 else '-Infinity')
        if isinstance(v, list):
            return [plain(x) for x in v]
        if isinstance(v, dict):
            return {k: plain(x) for k, x in v.items()}
        return v

    return {"value": plain(value)}


def main():
    rng = random.Random(1234)
    inputs = [s.encode('utf-8', 'surrogatepass') for s in SEEDS + BROKEN] + BYTES
    inputs += [mutate(rng, rng.choice(SEEDS)).encode('utf-8', 'surrogatepass') for _ in range(600)]
    seen, cases = set(), []
    for data in inputs:
        if data in seen:
            continue
        seen.add(data)
        cases.append({"input": data.hex(), **expected(data)})
    out = os.path.join(os.path.dirname(__file__), '..', 'tests', 'XLightsMcp.Audio.Tests', 'Fixtures', 'python_json.json')
    with open(out, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(cases, f, indent=1, ensure_ascii=True)
    print(len(cases), "cases,", sum('error' in c for c in cases), "errors")


main()
