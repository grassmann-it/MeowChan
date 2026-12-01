from pathlib import Path


# The us-east-1 mirrors from runs 46649157864 and 46649199843, in image priority order.
EC2_ARCHIVE = "us-east-1.ec2.archive.ubuntu.com/ubuntu/"
ARCHIVE = "https://archive.ubuntu.com/ubuntu/"
SECURITY = "https://security.ubuntu.com/ubuntu/"
RUNNER_MIRRORS = (
    (f"http://{EC2_ARCHIVE}", "priority:1"),
    (ARCHIVE, "priority:2"),
    (SECURITY, "priority:3"),
)
HTTPS_MIRRORS = (
    f"https://{EC2_ARCHIVE}",
    "https://azure.archive.ubuntu.com/ubuntu/",
    ARCHIVE,
    SECURITY,
)


def configure_mirror_list(path: Path) -> None:
    if not path.is_file():
        return
    entries = tuple(tuple(line.split()) for line in path.read_text().splitlines() if line.strip())
    if entries != RUNNER_MIRRORS:
        return

    # Keep mirror+file and the runner's signed Ubuntu sources. APT can fail over
    # per file while validating the same signed indexes and package hashes.
    contents = "".join(f"{url}\tpriority:{priority}\n" for priority, url in enumerate(HTTPS_MIRRORS, 1))
    path.write_text(contents)
    print(f"Ubuntu CI mirrors ({path}):\n{contents}", end="")


if __name__ == "__main__":
    configure_mirror_list(Path("/etc/apt/apt-mirrors.txt"))
