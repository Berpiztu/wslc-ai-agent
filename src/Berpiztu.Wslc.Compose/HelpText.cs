namespace Berpiztu.Wslc.Compose;

/// <summary>What <c>wslc-compose --help</c> prints.</summary>
internal static class HelpText
{
    public const string Text = """
        wslc-compose: Compose files on WSLC, through the WSLC AI Agent.

        Usage: wslc-compose [OPTIONS] COMMAND [SERVICE...]

        The command line is Compose's own: every option Compose has for these commands is known.
        The ones below are done. Of the rest, some ask for what already happens and change
        nothing; the others are not there yet, and the command says so and does nothing.

        After build, up, start, stop, restart and logs, the names of services: the command is then
        of those alone. Up and build take with them the services they depend on, and a service
        named is taken whatever its profiles.

        Commands:
          config    Read the Compose file and print it with what each line becomes on WSLC. Nothing is run.
          build     Build the images the file's services are built from. Nothing else is made.
          up        Create and start the project's containers; on a project that exists, only what changed.
          down      Stop and remove the project's containers and its networks.
          start     Start the project's containers, in the order its services depend on each other.
          stop      Stop the project's containers.
          restart   Restart the project's containers that are running.
          logs      Show what the project's containers wrote, as one log; -f to follow it.
          exec      Run a command in the container of a service that is running: exec web bash.
          ps        List the project's containers that are running; -a, all of them.
          ls        List the projects with a container running; -a, all of them.
          version   The version of wslc-compose and of the agent it talks to.

        Options:
          -f, --file FILE              The Compose file. Without it: compose.yaml, compose.yml,
                                       docker-compose.yaml or docker-compose.yml in this folder.
          -p, --project-name NAME      The project. Without it: the file's name, then its folder's.
              --project-directory DIR  The folder the file's relative paths start from. Without it: the file's.
              --profile NAME           A profile to take the services of; may be given several times.
              --env-file FILE          A file of NAME=value to read the file's variables from; may be given several times.
              --dry-run                Do nothing, and say what would be done.
              --agent URL              An agent on another machine. Without it: this machine's, which asks for no login.
              --token TOKEN            That agent's API token.
              --ansi auto|always|never Colour on what is printed. Without it: on a terminal, and not in a file or a pipe.
              --progress plain         The build's lines as they come, not drawn.
          -h, --help                   This text.
          -v, --version                The version of wslc-compose.

        Of 'build':
              --no-cache               Build every layer again, taking nothing an earlier build left.
              --pull                   Ask the registry for the base images again.
              --build-arg NAME=VALUE   A build argument, over the file's; may be given several times.

        Of 'up':
          -d, --detach                 Come back once the containers are up. Without it, up stays and shows their
                                       logs as they are written; Ctrl+C then stops them.
              --build                  Build the images of the services that have a build, from the cache where
                                       nothing changed. Without it, only the ones that are not there: after a
                                       change in the sources, up --build.
              --no-build               Build none; an image that is not there stops the up.
              --attach SERVICE         Show the logs of that service alone; may be given several times.
              --no-attach SERVICE      Do not show the logs of that one; may be given several times.
              --attach-dependencies    With services named, show the logs of the ones they depend on too.
              --force-recreate         Recreate the containers though nothing of them changed.
              --no-deps                The services named alone, without the ones they depend on.
              --wait                   Come back once the services are running, or healthy when they have a
                                       health check; it fails as soon as one cannot be.
              --wait-timeout SECONDS   Wait no longer than that.
          -t, --timeout SECONDS        What a container is given to stop before it is killed.
              --no-start               Create the containers and leave them stopped.
              --remove-orphans         Remove the project's containers whose service the file no longer has.
          -y, --yes                    Answer yes to what up asks: whether this file is to replace another one
                                       the project was saved from. Without a terminal to ask on, up stops there
                                       unless it is given.

        Of 'logs':
          -f, --follow                 Go on showing what is written, until Ctrl+C.
          -n, --tail N                 Begin with the last N lines of each container. Without it: all of them.
          -t, --timestamps             Each line with the moment it was written.
              --since TIME             From that moment on (RFC 3339, or Unix seconds).
              --no-log-prefix          The lines alone, not said by their containers.

        Of 'exec' (exec [OPTIONS] SERVICE COMMAND [ARGS...]):
          -T, --no-tty                 No terminal: the output as it comes, for a file or another program. Without it,
                                       a terminal whenever this command is on one.
          -e, --env NAME=VALUE         An environment variable for the command; may be given several times.
          -u, --user USER              Who runs it.
          -w, --workdir DIR            The folder it starts in, inside the container.
          -d, --detach                 Leave it running in the background.

        Of 'down':
          -v, --volumes                Remove the project's volumes too, and what they hold.

        Of 'down', 'stop' and 'restart':
          -t, --timeout SECONDS        What each container is given to stop before it is killed. Without it: its own.

        Of 'config':
          -q, --quiet                  Read and judge the file, and print nothing of it.
              --services, --profiles, --images, --volumes, --variables
                                       Print that list of the file's instead of the file, a name a line.

        Of 'ps' and 'ls':
          -a, --all                    The stopped ones too.
          -q, --quiet                  The containers' ids (ps) or the projects' names (ls), one a line.
              --services               The services that have a container (ps).
              --format table|json      As a table, or as JSON.

        Of 'version':
              --short                  The version's number and nothing else.

        The file's ${NAME} variables take the values this terminal has for them, then the ones of --env-file,
        then the ones in the .env beside the file. WSLC_COMPOSE_AGENT and WSLC_COMPOSE_TOKEN stand for
        --agent and --token; NO_COLOR set to anything, for --ansi never.
        """;
}
