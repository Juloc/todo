<p align="center"><img src="docs/pictures/head.webp" alt="To-Do: everything your home needs done, and who did it last"></p>

<p align="center">
  <a href="https://github.com/Juloc/todo/releases"><img src="https://img.shields.io/github/v/release/Juloc/todo?include_prereleases&display_name=release&label=release&color=2f9c6c" alt="Newest release"></a>
  <img src="https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/PostgreSQL-18-4169e1?logo=postgresql&logoColor=white" alt="PostgreSQL 18">
  <img src="https://img.shields.io/badge/Docker-ready-2496ed?logo=docker&logoColor=white" alt="Runs in Docker">
  <a href="https://github.com/Juloc/JulOS"><img src="https://img.shields.io/badge/part_of-JulOS-8b6fe0" alt="Part of JulOS"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-MIT-2ea44f" alt="MIT licence"></a>
</p>

<p align="center">
  <a href="#install-it">Install</a> ·
  <a href="https://github.com/Juloc/todo/releases">What is new</a> ·
  <a href="https://github.com/Juloc/JulOS">JulOS</a> ·
  <a href="https://github.com/Juloc/todo/issues">Something is wrong?</a>
</p>

## Today first

What is due stands on top. One tap and it is done, one more and it is back.

![What is due today, tomorrow and later](docs/pictures/today.webp)

## Chores that come back by themselves

Seven days after the bathroom was last cleaned, every Monday, or whenever you like.

<img src="docs/pictures/chores-phone.webp" width="49%" alt="The chores of today on a phone"> <img src="docs/pictures/chores-phone-dark.webp" width="49%" alt="The chores on a phone in the dark">

## Who cleaned the bathroom last?

To-Do remembers every time, for months. It can also take turns for you, so nobody has to argue.

![Who cleaned the bathroom, month by month](docs/pictures/history.webp)

## Yours or everybody's

Keep a list to yourself, or share it with the whole house. Google Tasks stays in step if you like.

![The areas of the home with their chores](docs/pictures/areas.webp)

## At home in JulOS

<a href="https://github.com/Juloc/JulOS"><img src="docs/pictures/julos.webp" alt="Part of JulOS: your own desk in the browser, one sign-in for all your apps"></a>

To-Do opens in a window on your JulOS desk, next to your mail, your files and everything else. You sign in once. It also runs fine on its own.

## Install it

Open the store in [JulOS](https://github.com/Juloc/JulOS), choose To-Do and press Install.

Without JulOS, all you need is Docker and one file:

```bash
curl -O https://raw.githubusercontent.com/Juloc/todo/main/docker-compose.yml
docker compose up -d
docker compose logs app
```

Open `http://localhost:8080` and type in the setup code from the last command.

To update, run `docker compose pull` and then `docker compose up -d` again.

A reverse proxy, backups and Google Tasks: [docs/INSTALL.md](docs/INSTALL.md).
