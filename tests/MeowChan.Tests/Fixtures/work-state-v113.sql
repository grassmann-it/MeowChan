-- v1.1.3 WorkStateStore.Initialize, WriteResource and MediaWork (web JSON, numeric enums).
-- The test binds the two absolute paths for its own platform.
PRAGMA user_version=1;
CREATE TABLE work_resources(url TEXT PRIMARY KEY,payload TEXT NOT NULL);
CREATE TABLE work_media(resource_url TEXT NOT NULL,generation INTEGER NOT NULL,media_id TEXT NOT NULL,
    variant TEXT NOT NULL DEFAULT 'original',target TEXT NOT NULL,payload TEXT NOT NULL,
    PRIMARY KEY(resource_url,generation,media_id,variant,target));
INSERT INTO work_resources VALUES($url, json_object('url',$url,'outputRoot',$root,'generation',1,
    'intent',0,'isThread',json('true'),'discovered',json('false'),'source',0,'endObservedAt',null,
    'capturePending',json('false'),'finalSnapshotJson',null));
INSERT INTO work_media VALUES($url,1,'legacy','original',$target,json_object(
    'resourceUrl',$url,'generation',1,'mediaIdentifier','legacy','variant','original','destinationPath',$target,
    'downloadUrl','https://stub.test/legacy.bin','expectedMd5',null,'expectedSha256',null,'expectedSha1',null,
    'providerSizeHint',null,'acquisitionRevisionKey',null,'attachmentReferences',json('[]'),'committedAssetId',$asset,
    'expectedSize',4,'originalFileName',null,'legacyPath',null,'status',2,'attempts',3,'consecutiveNotFound',0,
    'lastAttemptAt',null,'dueAt',null,'failure',null,'httpStatus',200,'manualAttempt',json('false')));
