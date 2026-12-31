#!/usr/bin/env python3
"""Describe delivered plugins and exercise source operations with an SDK-inaccessible Linux worker.

An isolated packaging probe, not the production session/HTTP/filter acceptance suite.
"""
import base64
import hashlib
import json
import os
from pathlib import Path
import select
import shutil
import struct
import subprocess
import sys
import time


def exact(process, count, deadline):
    chunks = []
    while count:
        remaining = deadline - time.monotonic()
        if remaining <= 0 or not select.select([process.stdout], [], [], remaining)[0]:
            raise TimeoutError('Worker protocol response timed out')
        chunk = os.read(process.stdout.fileno(), count)
        if not chunk:
            raise EOFError('Worker exited before completing its response')
        chunks.append(chunk); count -= len(chunk)
    return b''.join(chunks)


def receive(process):
    deadline = time.monotonic() + 10
    size = struct.unpack('<i', exact(process, 4, deadline))[0]
    if not 0 < size <= 16 * 1024 * 1024:
        raise ValueError('Worker response exceeded protocol size')
    return json.loads(exact(process, size, deadline))


def envelope(operation, request, payload):
    return {'version': 1, 'direction': 'request', 'operation': operation, 'requestId': request,
            'workerInstance': 'delivery-worker', 'buildRevision': 'delivery-build', 'configurationRevision': 'delivery-config',
            'resourceId': None, 'generation': None, 'ruleRevision': None, 'grantRevision': None,
            'parentRequestId': None, 'payload': payload}


def write_frame(process, value):
    data = json.dumps(value).encode()
    process.stdin.write(struct.pack('<i', len(data)) + data); process.stdin.flush()


def send(process, value, http_fixture=None):
    write_frame(process, value)
    response = receive(process)
    if http_fixture is not None:
        source_id, url, body = http_fixture
        assert response['direction'] == 'service' and response['operation'] == 'http', response
        assert response['parentRequestId'] == value['requestId'], response
        request = response['payload']
        assert (request['sourceId'], request['method'], request['url']) == (source_id, 'Get', url), request
        payload = {'kind': 'response', 'statusCode': 200, 'finalUri': url,
                   'headers': {'Content-Type': 'application/json'},
                   'body': base64.b64encode(body.encode()).decode('ascii')}
        write_frame(process, dict(response, direction='serviceResult', payload=payload))
        response = receive(process)
    assert response['requestId'] == value['requestId'] and response['operation'] == value['operation'], response
    assert response['direction'] == 'response', response
    assert response['version'] == value['version'] and response['workerInstance'] == value['workerInstance'], response
    return response['payload']


source_probes = {
    'meowchan.official.4chan': [(
        '4chan', 'catalog', {'board': {'sourceId': '4chan', 'boardId': 'g'}},
        'https://a.4cdn.org/g/catalog.json', '[{"threads":[{"no":42}]}]')],
    'meowchan.official.danbooru': [(
        'danbooru', 'booru.search', {'sourceId': 'danbooru', 'query': 'cat', 'page': 1, 'limit': 20, 'beforePostId': '1004'},
        'https://danbooru.donmai.us/posts.json?tags=cat&page=b1004&limit=20', '[{"id":1003,"rating":"g"}]'), (
        'aibooru', 'booru.search', {'sourceId': 'aibooru', 'query': 'rating:g', 'page': 1, 'limit': 1, 'beforePostId': '1004'},
        'https://aibooru.online/posts.json?tags=rating%3Ag&page=b1004&limit=1',
        '[{"id":1003,"rating":"g","preview_file_url":"//cdn.aibooru.download/preview.jpg"}]')],
    'meowchan.official.gelbooru02': [(
        'gelbooru', 'booru.search', {'sourceId': 'gelbooru', 'query': 'scenery', 'page': 1, 'limit': 1, 'beforePostId': '1004'},
        'https://gelbooru.com/index.php?page=dapi&s=post&q=index&json=1&tags=scenery%20id%3A%3C1004&limit=1&pid=0',
        '{"@attributes":{"count":2},"post":[{"id":1003,"rating":"general"}]}')],
    'meowchan.official.philomena': [(
        'derpibooru', 'booru.search', {'sourceId': 'derpibooru', 'query': 'scenery rating:safe', 'page': 2, 'limit': 2},
        'https://derpibooru.org/api/v1/json/search/images?q=scenery%2C%20safe&page=2&per_page=2&sf=id&sd=desc',
        '{"images":[{"id":1003,"hidden_from_users":false,"tags":["safe"]},'
        '{"id":1002,"hidden_from_users":false,"tags":["safe"]}],"total":5}')],
}

booru_sources = {
    'meowchan.official.danbooru': ('danbooru', 'aibooru'),
    'meowchan.official.e621': ('e621', 'e926'),
    'meowchan.official.gelbooru02': ('safebooruorg', 'gelbooru'),
    'meowchan.official.moebooru': ('konachan', 'yandere'),
    'meowchan.official.philomena': ('derpibooru',),
}


def assert_source_result(source_id, operation, result):
    assert result['kind'] == 'snapshot', result
    if operation == 'catalog':
        threads = result['snapshot']['threads']
        assert [thread['id'] for thread in threads] == [{'sourceId': '4chan', 'boardId': 'g', 'threadId': '42'}], result
    elif operation == 'booru.search':
        posts = result['page']['posts']
        ids = ('1003', '1002') if source_id == 'derpibooru' else ('1003',)
        assert [post['id'] for post in posts] == [{'sourceId': source_id, 'postId': post_id} for post_id in ids], result
        if source_id == 'aibooru':
            assert posts[0]['rawRating'] == 'g', result
            assert posts[0]['media'][0]['url'] == 'https://cdn.aibooru.download/preview.jpg', result
            assert result['page']['nextBeforePostId'] == '1003', result
        elif source_id == 'gelbooru':
            assert result['page']['nextBeforePostId'] == '1003' and not result['page']['isEnd'], result
        elif source_id == 'derpibooru':
            assert [post['rawRating'] for post in posts] == ['safe', 'safe'], result
            assert result['page']['page'] == 2 and not result['page']['isEnd'], result
            assert result['page'].get('nextBeforePostId') is None, result


def main():
    bundle = Path(sys.argv[1]).resolve(strict=True)
    output = Path(sys.argv[2]).resolve()
    output.mkdir(parents=True, exist_ok=True)
    if not shutil.which('bwrap'):
        raise SystemExit('bubblewrap is required for an SDK-inaccessible worker proof')
    apphost = bundle / 'MeowChan'
    if not apphost.is_file() or (bundle / 'plugin-worker').exists():
        raise SystemExit('Expected a packaged Linux apphost with the integrated worker')
    results = []
    expected_ids = {'MeowChan.Plugin.FourChan': 'meowchan.official.4chan', 'MeowChan.Plugin.EightKun': 'meowchan.official.8kun',
                    'MeowChan.Plugin.Danbooru': 'meowchan.official.danbooru', 'MeowChan.Plugin.VichanFamily': 'meowchan.source.vichan', 'MeowChan.Plugin.Kohlchan': 'meowchan.source.kohlchan',
                    'MeowChan.ImageDimensionsFilter': 'meowchan.example.image-dimensions',
                    'MeowChan.Plugin.Endchan': 'meowchan.source.endchan',
                    'MeowChan.FileRulesFilter': 'meowchan.filter.file-rules',
                    'MeowChan.HashBlocklistFilter': 'meowchan.filter.hash-blocklist',
                    'MeowChan.AnimationFormatFilter': 'meowchan.filter.animation-format',
                    'MeowChan.PngMetadataFilter': 'meowchan.filter.png-metadata',
                    'MeowChan.Plugin.Dvach': 'meowchan.source.2ch',
                    'MeowChan.Plugin.JschanFamily': 'meowchan.source.jschan',
                    'MeowChan.Plugin.ExperimentalImageboards': 'meowchan.source.experimentalimageboards',
                    'MeowChan.Plugin.SevenChan': 'meowchan.source.sevenchan',
                    'MeowChan.Plugin.BbwChan': 'meowchan.source.bbwchan',
                    'MeowChan.Plugin.CapybaraChan': 'meowchan.source.capybarachan',
                    'MeowChan.Plugin.EightchanMoe': 'meowchan.source.eightchanmoe',
                    'MeowChan.Plugin.Fchan': 'meowchan.source.fchan',
                    'MeowChan.Plugin.Gelbooru02': 'meowchan.official.gelbooru02',
                    'MeowChan.Plugin.Moebooru': 'meowchan.official.moebooru',
                    'MeowChan.Plugin.E621': 'meowchan.official.e621',
                    'MeowChan.Plugin.Philomena': 'meowchan.official.philomena'}
    blocked_ids = {'meowchan.source.anonimageboards', 'meowchan.source.gurocx'}
    manifests = sorted((bundle / 'plugins').glob('*.plugin.json'))
    assert {path.stem.removesuffix(".plugin") for path in manifests} == set(expected_ids)
    for index, manifest_path in enumerate(manifests):
        manifest = json.loads(manifest_path.read_text())
        plugin_id = expected_ids[manifest_path.name.removesuffix('.plugin.json')]
        probes = source_probes.get(plugin_id, [])
        required = ['describe'] if not probes else ['describe', 'http', *dict.fromkeys(probe[1] for probe in probes)]
        relative_assembly = manifest['AssemblyRelativePath']
        assembly_sha = hashlib.sha256((bundle / 'plugins' / relative_assembly).read_bytes()).hexdigest()
        assert assembly_sha == manifest['AssemblySha256'], manifest
        work = output / (str(index) + ' isolated work')
        work.mkdir()
        args = ['bwrap', '--die-with-parent', '--unshare-net', '--unshare-pid', '--clearenv',
                '--ro-bind', '/usr', '/usr', '--ro-bind', '/lib', '/lib', '--ro-bind', '/lib64', '/lib64',
                '--tmpfs', '/usr/share/dotnet', '--proc', '/proc', '--dev', '/dev', '--tmpfs', '/tmp',
                '--ro-bind', str(bundle), '/application', '--bind', str(work), '/work', '--chdir', '/work',
                '--setenv', 'PATH', '/no-sdk', '--setenv', 'HOME', '/no-home', '--setenv', 'DOTNET_ROOT', '/no-sdk',
                '/application/MeowChan', '--meowchan-plugin-worker']
        with (work / 'stderr.txt').open('wb') as stderr:
            process = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr, start_new_session=True)
            try:
                hello = send(process, envelope('hello', 'hello-1', {'requiredOperations': required}))
                assert set(required).issubset(hello['operations']), hello
                source_ids = booru_sources.get(plugin_id, [probe[0] for probe in probes])
                source_settings = {source_id: {'schemaVersion': '1', 'values': []} for source_id in source_ids}
                description = send(process, envelope('describe', 'describe-1', {
                    'assemblyPath': '/application/plugins/' + relative_assembly, 'resourcePaths': {},
                    'configuration': {'revision': 'delivery-config', 'pluginSettings': {'schemaVersion': '1', 'values': []},
                                      'sourceSettings': source_settings},
                    'validateConfiguration': bool(source_settings)}))
                assert description['pluginId'] == plugin_id, description
                if source_settings:
                    assert {source['sourceId'] for source in description['sources']} == set(source_settings), description
                if plugin_id in blocked_ids:
                    # Documented technical blocks register no route; they must say so explicitly.
                    assert not description['sources'] and not description['filters'], description
                    assert any(item['key'] == 'block' for item in description['information']), description
                else:
                    assert description['sources'] or description['filters'], description
                operation = None
                for probe_index, (source_id, operation, request, url, body) in enumerate(probes, start=1):
                    result = send(process, envelope(operation, f'source-{probe_index}', request), (source_id, url, body))
                    assert_source_result(source_id, operation, result)
                process.stdin.close()
                assert process.wait(timeout=5) == 0
                results.append({'manifest': manifest_path.name, 'pluginId': plugin_id,
                                'assemblySha256': assembly_sha, 'sdkFingerprint': manifest['SdkFingerprint'],
                                'sdkVersion': description['sdkVersion'], 'operation': operation,
                                'sourceIds': [source['sourceId'] for source in description['sources']],
                                'filterKeys': [item['key'] for item in description['filters']], 'exitCode': process.returncode})
            finally:
                if process.poll() is None:
                    process.kill(); process.wait(timeout=5)
                if not process.stdin.closed: process.stdin.close()
                process.stdout.close()
    with apphost.open('rb') as stream:
        apphost_sha256 = hashlib.file_digest(stream, 'sha256').hexdigest()
    report = {'sdkAccessible': False, 'networkAvailable': False, 'installationReadOnly': True,
              'foreignWorkingDirectory': True, 'nativePlatform': 'linux-x64',
              'apphostSha256': apphost_sha256,
              'workerSwitch': '--meowchan-plugin-worker', 'results': results}
    (output / 'RESULT.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps({'passed': len(results), 'report': str(output / 'RESULT.json')}))


if __name__ == '__main__':
    main()
