-- v1.1.3 WorkStateStore schema 1 (web JSON, numeric enums, no verificationReceipt or targetVolume).
PRAGMA user_version=1;
CREATE TABLE work_resources(url TEXT PRIMARY KEY,payload TEXT NOT NULL);
CREATE TABLE work_media(resource_url TEXT NOT NULL,generation INTEGER NOT NULL,media_id TEXT NOT NULL,
    variant TEXT NOT NULL DEFAULT 'original',target TEXT NOT NULL,payload TEXT NOT NULL,
    PRIMARY KEY(resource_url,generation,media_id,variant,target));
INSERT INTO work_resources VALUES($url, json_object(
    'url',$url,'outputRoot',$root,'generation',1,
    'intent',0,'isThread',json('true'),'discovered',json('false'),'source',0,'endObservedAt',null,
    'capturePending',json('false'),'finalSnapshotJson',null));
INSERT INTO work_media VALUES($url,1,'1700000000001','original',$target,json_object(
    'resourceUrl',$url,'generation',1,'mediaIdentifier','1700000000001','variant','original','destinationPath',$target,
    'downloadUrl','https://i.4cdn.org/g/1700000000001.png','expectedMd5','qe7rAdb0hMIzNSgiNyPR1Q==',
    'expectedSha256',null,'expectedSha1',null,'providerSizeHint',null,'acquisitionRevisionKey',null,
    'attachmentReferences',json('[]'),'committedAssetId','b807d0a94134a709ac23131d668b69bced42802e42f1dd75984e539ef329ba09',
    'expectedSize',112,'originalFileName','upgrade-fixture.png','legacyPath',null,
    'status',2,'attempts',1,'consecutiveNotFound',0,'lastAttemptAt',null,'dueAt',null,
    'failure',null,'httpStatus',200,'manualAttempt',json('false')));
