#!/usr/bin/env python3
"""GUI scene assignments and declared budgets for explicit shards."""
import argparse

DEDICATED = {'first_run': 2, 'preference_startup': 3, 'scoped_diagnostics': 4,
             'gif_playback': 5, 'gallery_errors': 6, 'reader_media': 7,
             'gallery_features': 8, 'media_input': 2, 'tray_lifecycle': 3}
SPLIT_FAMILIES = {'gif_playback', 'gallery_errors'}
PREREQUISITES = ['smoke_restore', 'smoke_assets', 'smoke_build', 'plugin_delivery']


def owners(workers):
    if workers == 8:
        return {name: owner for name, owner in DEDICATED.items() if name not in SPLIT_FAMILIES}
    if workers in (4, 5):
        assigned = {name: 2 + (owner - 2) % 3 for name, owner in DEDICATED.items()}
        assigned['preference_startup'] = 1
        assigned['tray_lifecycle'] = 1
        assigned['media_input'] = 3  # Balance the 240s native-input driver off lane B.
        return {name: owner for name, owner in assigned.items() if name not in SPLIT_FAMILIES}
    raise ValueError('GUI worker count must be 4, 5 or 8')


def scenes_for(required, shard, workers=8, *, timeout=180):
    dedicated = owners(workers)
    if shard not in range(1, workers + 1):
        raise ValueError('invalid GUI shard')
    # Native primary retains release/upgrade work. Portable shards distribute
    # the declared app deadlines across every worker, including the fifth lane.
    if workers != 8:
        load = [0] * workers
        for name, owner in dedicated.items():
            load[owner - 1] += dedicated_timeout(name)
        assignment = {}
        # Longest GUI cells first, stable original order for equal budgets.
        for name in sorted(required, key=lambda name: -scene_timeout(name, timeout)):
            owner = min(range(workers), key=lambda i: (load[i], i))
            load[owner] += scene_timeout(name, timeout)
            assignment[name] = owner + 1
        return [name for name in required if assignment[name] == shard]

    # Keep at most five scenes on the secondary native workers. Put only the
    # excess on the primary so the rest of the assignment stays stable.
    secondary_end = 1 + (workers - 1) * 5
    if shard == 1:
        return required[:1] + required[secondary_end:]
    # Worker 3 also runs preference startup and the tray lifecycle. Give
    # the longer English matrix to worker 4 without moving other scenes.
    secondary = list(required[1:secondary_end])
    if 'settings-fields-en-1' in secondary and 'settings-fields-en-2' in secondary:
        first = secondary.index('settings-fields-en-1')
        second = secondary.index('settings-fields-en-2')
        secondary[first], secondary[second] = secondary[second], secondary[first]
    return secondary[shard - 2::workers - 1]


def scene_timeout(name, default):
    if name == 'reader-navigation':
        # This one process also checks favorites, quote history and every toolbar
        # layout. A successful single-core run took nearly six minutes to close.
        return max(480, default)
    if name in ('settings-fields-de-1', 'settings-fields-en-1'):
        # The Intel Mac reached fields 20 (DE) and 19 (EN) of 22 in 300 s.
        return max(420, default)
    if name.startswith('settings-fields-'):
        # These complete field matrices exceed 180 s on Windows and Linux ARM64.
        return max(300, default)
    return 300 if name.startswith(('gif-', 'gallery-errors-')) else default


def dedicated_timeout(name):
    return {'media_input': 240, 'tray_lifecycle': 180}.get(name, 300)


def budgets(required, shard, runner_os, scenario='all', *, workers=None, runner_arch=None, timeout=None):
    mac = runner_os == 'macOS'
    if workers is None:
        workers = 8 if mac else 5
    if timeout is None:
        timeout = 300 if mac else 180
    scenes = scenes_for(required, shard, workers, timeout=timeout)
    apps = sum(scene_timeout(name, timeout) for name in scenes)
    dedicated = [name for name, owner in owners(workers).items() if owner == shard
                 and (scenario == 'all' or name not in ('media_input', 'tray_lifecycle'))]
    dedicated_seconds = sum(dedicated_timeout(name) for name in dedicated)
    offline = (32 if mac else 35) * 60 if scenario == 'all' else 0
    audio = sum(45 for name in scenes if runner_os == 'Linux' and name.startswith('gallery-errors-'))
    declared = apps + dedicated_seconds + offline
    limit = (66 if mac else 73) * 60
    job_minutes = (115 if runner_arch == 'X64' else 85) if mac else (95 if runner_os == 'Windows' else 75)
    return dict(scene_app_seconds=apps, dedicated_app_seconds=dedicated_seconds,
                offline_step_seconds=offline, declared_app_plus_offline_seconds=declared,
                app_plus_offline_limit_seconds=limit, app_plus_offline_fits=declared <= limit,
                registry_deadline_seconds=120, runner_outer_overhead_seconds=45 * len(scenes) + audio,
                outer_expiry_cleanup_max_seconds=35, job_timeout_seconds=job_minutes * 60,
                excludes=['build/restore', 'fixture suites/upgrades', 'desktop preparation',
                          'capture/runner overhead', 'private audio startup', 'artifact upload'],
                whole_job_worst_case_fits=False)


def overlay(required, shard, runner_os='macOS', scenario='all'):
    workers = 8 if runner_os == 'macOS' else 5
    assigned = owners(workers)
    if scenario == 'gui-only':
        assigned = {s: owner for s, owner in assigned.items() if s not in ('media_input', 'tray_lifecycle')}
    elif scenario != 'all':
        raise ValueError('GUI overlay supports only all/gui-only')
    if shard not in range(1, workers + 1):
        raise ValueError('invalid GUI shard')
    prerequisites = PREREQUISITES + (['linux_setup'] if runner_os == 'Linux' else ['prepare_desktop'])
    result = [step for step in required if step not in DEDICATED]
    for step in prerequisites + ['smoke_normal'] + [s for s, owner in assigned.items() if owner == shard]:
        if step not in result:
            result.append(step)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--required', required=True)
    parser.add_argument('--shard', required=True, type=int)
    parser.add_argument('--runner-os', required=True, choices=['macOS', 'Windows', 'Linux'])
    parser.add_argument('--scenario', default='all', choices=['all', 'gui-only'])
    args = parser.parse_args()
    print(','.join(overlay(args.required.split(','), args.shard, args.runner_os, args.scenario)))


if __name__ == '__main__':
    main()
