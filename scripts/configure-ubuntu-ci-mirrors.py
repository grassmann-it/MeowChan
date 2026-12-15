from pathlib import Path


# Commercial US EC2 regions. The registry failures were in us-east-1 and us-west-2.
EC2_ARCHIVES = tuple(
    f"{region}.ec2.archive.ubuntu.com/ubuntu/"
    for region in ("us-east-1", "us-east-2", "us-west-1", "us-west-2")
)
ARCHIVE = "https://archive.ubuntu.com/ubuntu/"
SECURITY = "https://security.ubuntu.com/ubuntu/"
RUNNER_MIRRORS = {
    (
        (f"http://{ec2}", "priority:1"),
        (ARCHIVE, "priority:2"),
        (SECURITY, "priority:3"),
    ): f"https://{ec2}"
    for ec2 in EC2_ARCHIVES
}


def configure_mirror_list(path: Path) -> None:
    if not path.is_file():
        return
    entries = tuple(tuple(line.split()) for line in path.read_text().splitlines() if line.strip())
    ec2_https = RUNNER_MIRRORS.get(entries)
    if ec2_https is None:
        return

    # Keep mirror+file and the runner's signed Ubuntu sources. APT can fail over
    # per file while validating the same signed indexes and package hashes.
    https_mirrors = (ec2_https, "https://azure.archive.ubuntu.com/ubuntu/", ARCHIVE, SECURITY)
    contents = "".join(f"{url}\tpriority:{priority}\n" for priority, url in enumerate(https_mirrors, 1))
    path.write_text(contents)
    print(f"Ubuntu CI mirrors ({path}):\n{contents}", end="")


if __name__ == "__main__":
    configure_mirror_list(Path("/etc/apt/apt-mirrors.txt"))
