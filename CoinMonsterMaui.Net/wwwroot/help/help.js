// Help page (Pages/Help.razor): jump to a section inside the page's own scroll container - a plain "#anchor" link
// would make the Blazor router leave the page (base href "/").
export function scrollToSection(id) {
    document.getElementById(id)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
}
